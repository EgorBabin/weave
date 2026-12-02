using System.Diagnostics;
using System.Runtime.InteropServices;
using Weave.Core.Net;
using Weave.Core.Protocol;

namespace Weave.Core.Features;

public interface IPowerPlatform
{
    void Run(string action);
}

public sealed class WindowsPowerPlatform : IPowerPlatform
{
    public void Run(string action)
    {
        Log.Info($"Power action: {action}");
        switch (action)
        {
            case "lock": LockWorkStation(); break;
            case "sleep": Sleep(); break;
            case "hibernate": SetSuspendState(true, false, false); break;
            case "restart": Shutdown("/r /t 0"); break;
            case "shutdown": Shutdown("/s /t 0"); break;
            default: throw new ArgumentException($"Unknown power action '{action}'");
        }
    }

    /// <summary>
    /// Modern Standby (S0 low power idle) laptops have no S3: SetSuspendState(false) silently hibernates there.
    /// On those we do what the power button does — lock and switch the display off — and Windows drops into
    /// standby by itself. Classic S3 machines get a real suspend.
    /// </summary>
    private static void Sleep()
    {
        if (SupportsModernStandby())
        {
            LockWorkStation();
            Thread.Sleep(500);
            SendMessage(new IntPtr(0xFFFF) /* HWND_BROADCAST */, 0x0112 /* WM_SYSCOMMAND */, new IntPtr(0xF170) /* SC_MONITORPOWER */, new IntPtr(2));
        }
        else
        {
            SetSuspendState(false, false, false);
        }
    }

    internal static bool SupportsModernStandby()
    {
        // SYSTEM_POWER_CAPABILITIES.AoAc (byte offset 20) = "always on, always connected" = S0 low power idle.
        var caps = new byte[76];
        return GetPwrCapabilities(caps) && caps[20] != 0;
    }

    private static void Shutdown(string args) =>
        Process.Start(new ProcessStartInfo("shutdown.exe", args) { CreateNoWindow = true, UseShellExecute = false });

    [DllImport("user32.dll")] private static extern bool LockWorkStation();
    [DllImport("powrprof.dll")] private static extern bool SetSuspendState(bool hibernate, bool force, bool disableWakeEvent);
    [DllImport("powrprof.dll")] private static extern bool GetPwrCapabilities(byte[] capabilities);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
}

public sealed record PowerTimer(string Action, DateTimeOffset At);

/// <summary>Power actions and the shutdown/sleep timer (PROTOCOL.md §9).</summary>
public sealed class PowerControl : IDisposable
{
    public static readonly string[] Actions = ["lock", "sleep", "hibernate", "restart", "shutdown"];
    public static readonly TimeSpan WarningLead = TimeSpan.FromSeconds(60);

    private readonly WeaveHost _host;
    private readonly IPowerPlatform _platform;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private ITimer? _fire;
    private ITimer? _warn;

    public PowerControl(WeaveHost host, IPowerPlatform platform, TimeProvider? time = null)
    {
        _host = host;
        _platform = platform;
        _time = time ?? TimeProvider.System;
        host.AddCapability(Capabilities.Power);
        host.RegisterHandler(FeatureTypes.PowerAction, OnActionAsync);
        host.RegisterHandler(FeatureTypes.PowerTimerSet, OnTimerSetAsync);
        host.RegisterHandler(FeatureTypes.PowerTimerCancel, (_, _) => { Cancel(); return Task.CompletedTask; });
        host.SessionStarted += s => _ = SendStateAsync(s);
    }

    public PowerTimer? Timer { get; private set; }

    /// <summary>Runs a power action now (used by the Telegram bot and the PC UI).</summary>
    public void RunNow(string action)
    {
        if (!Actions.Contains(action)) throw new ArgumentException($"Unknown power action '{action}'");
        _ = Task.Delay(500).ContinueWith(_ => _platform.Run(action));
    }

    /// <summary>Raised on any timer change (set, cancel, fired).</summary>
    public event Action<PowerTimer?>? TimerChanged;

    /// <summary>Raised <see cref="WarningLead"/> before the timer fires, so the UI can offer "Cancel".</summary>
    public event Action<PowerTimer>? TimerWarning;

    public void Schedule(string action, DateTimeOffset at)
    {
        if (!Actions.Contains(action) || action == "lock") throw new ArgumentException($"Bad timer action '{action}'");
        lock (_lock)
        {
            DisposeTimers();
            var timer = new PowerTimer(action, at);
            Timer = timer;
            var due = at - _time.GetUtcNow();
            if (due < TimeSpan.Zero) due = TimeSpan.Zero;
            _fire = _time.CreateTimer(_ => Fire(timer), null, due, Timeout.InfiniteTimeSpan);
            var warnDue = due - WarningLead;
            if (warnDue > TimeSpan.Zero)
                _warn = _time.CreateTimer(_ => TimerWarning?.Invoke(timer), null, warnDue, Timeout.InfiniteTimeSpan);
            else
                TimerWarning?.Invoke(timer);
        }
        Log.Info($"Power timer: {action} at {at.ToLocalTime():HH:mm:ss}");
        Changed();
    }

    public void Cancel()
    {
        lock (_lock)
        {
            if (Timer is null) return;
            DisposeTimers();
            Timer = null;
        }
        Log.Info("Power timer cancelled");
        Changed();
    }

    private void Fire(PowerTimer timer)
    {
        lock (_lock)
        {
            if (Timer != timer) return;
            DisposeTimers();
            Timer = null;
        }
        Changed();
        try { _platform.Run(timer.Action); }
        catch (Exception e) { Log.Error("Power timer action failed", e); }
    }

    private Task OnActionAsync(PeerSession s, Envelope env)
    {
        var action = env.BodyAs<PowerActionBody>().Action;
        if (!Actions.Contains(action))
            return s.SendAsync(MessageTypes.Error, new ErrorBody("bad_request", $"unknown action {action}"), env.Id);
        // Let the phone get its TCP ACK before the PC goes away.
        _ = Task.Delay(300).ContinueWith(_ => _platform.Run(action));
        return Task.CompletedTask;
    }

    private Task OnTimerSetAsync(PeerSession s, Envelope env)
    {
        var body = env.BodyAs<PowerTimerSetBody>();
        try { Schedule(body.Action, DateTimeOffset.FromUnixTimeMilliseconds(body.At)); }
        catch (ArgumentException e) { return s.SendAsync(MessageTypes.Error, new ErrorBody("bad_request", e.Message), env.Id); }
        return Task.CompletedTask;
    }

    private PowerTimerStateBody State() => Timer is { } t
        ? new PowerTimerStateBody(t.Action, t.At.ToUnixTimeMilliseconds())
        : new PowerTimerStateBody();

    private Task SendStateAsync(PeerSession s) =>
        s.Supports(Capabilities.Power) ? s.SendAsync(FeatureTypes.PowerTimerState, State()) : Task.CompletedTask;

    private void Changed()
    {
        TimerChanged?.Invoke(Timer);
        _ = _host.BroadcastAsync(FeatureTypes.PowerTimerState, State(), Capabilities.Power);
    }

    private void DisposeTimers()
    {
        _fire?.Dispose();
        _warn?.Dispose();
        _fire = _warn = null;
    }

    public void Dispose()
    {
        lock (_lock) DisposeTimers();
    }
}
