using Weave.Core.Net;
using Weave.Core.Protocol;

namespace Weave.Core.Features;

/// <summary>Local DND / mute state, abstracted for tests (real one: <see cref="WindowsFocusPlatform"/>).</summary>
public interface IFocusPlatform
{
    bool? GetDnd();
    Task<bool> SetDndAsync(bool on);
    bool? GetMuted();
    bool SetMuted(bool muted);
}

public sealed class WindowsFocusPlatform : IFocusPlatform
{
    public bool? GetDnd() => Platform.QuietHours.GetActive();
    public Task<bool> SetDndAsync(bool on) => Platform.QuietHours.SetActiveAsync(on);
    public bool? GetMuted() => Platform.SystemAudio.GetMute();
    public bool SetMuted(bool muted) => Platform.SystemAudio.SetMute(muted);
}

public sealed record FocusSettings
{
    public bool DndFromPhone { get; init; } = true;
    public bool DndToPhone { get; init; } = true;
    public bool SilentFromPhone { get; init; } = true;
    public bool SilentToPhone { get; init; } = true;
}

/// <summary>
/// Remembers values we just applied because a peer asked, so the resulting local change event
/// is not bounced back (PROTOCOL.md §8 loop protection).
/// </summary>
public sealed class EchoGuard(TimeProvider time, TimeSpan window)
{
    private bool? _value;
    private DateTimeOffset _at;

    public void Remember(bool value)
    {
        _value = value;
        _at = time.GetUtcNow();
    }

    public bool IsEcho(bool value) => _value == value && time.GetUtcNow() - _at < window;
}

/// <summary>Focus (DND + silent) sync between the PC and phones (PROTOCOL.md §8).</summary>
public sealed class FocusSync : IDisposable
{
    private readonly WeaveHost _host;
    private readonly IFocusPlatform _platform;
    private readonly Func<FocusSettings> _settings;
    private readonly EchoGuard _dndGuard;
    private readonly EchoGuard _muteGuard;
    private readonly Timer? _poll;
    private bool? _lastDnd;
    private bool? _lastMuted;

    public FocusSync(WeaveHost host, IFocusPlatform platform, Func<FocusSettings> settings,
        TimeProvider? time = null, bool startPolling = true)
    {
        _host = host;
        _platform = platform;
        _settings = settings;
        var t = time ?? TimeProvider.System;
        _dndGuard = new EchoGuard(t, TimeSpan.FromSeconds(5));
        _muteGuard = new EchoGuard(t, TimeSpan.FromSeconds(5));
        _lastDnd = platform.GetDnd();
        _lastMuted = platform.GetMuted();

        host.AddCapability(Capabilities.Focus);
        host.RegisterHandler(FeatureTypes.FocusState, OnRemoteStateAsync);
        host.SessionStarted += s => _ = SendStateAsync(s);
        // Neither WNF nor Core Audio give us a cheap managed callback; polling once a second is plenty.
        if (startPolling) _poll = new Timer(_ => _ = PollAsync(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    public event Action<string>? Warning;

    /// <summary>Checks local state and broadcasts changes that the user (not a peer) made.</summary>
    public async Task PollAsync()
    {
        var dnd = _platform.GetDnd();
        var muted = _platform.GetMuted();
        bool? sendDnd = null, sendSilent = null;
        var s = _settings();

        if (dnd is { } d && d != _lastDnd)
        {
            _lastDnd = d;
            if (!_dndGuard.IsEcho(d) && s.DndToPhone) sendDnd = d;
        }
        if (muted is { } m && m != _lastMuted)
        {
            _lastMuted = m;
            if (!_muteGuard.IsEcho(m) && s.SilentToPhone) sendSilent = m;
        }
        if (sendDnd is not null || sendSilent is not null)
            await _host.BroadcastAsync(FeatureTypes.FocusState, new FocusStateBody(sendDnd, sendSilent), Capabilities.Focus);
    }

    private Task SendStateAsync(PeerSession session)
    {
        if (!session.Supports(Capabilities.Focus)) return Task.CompletedTask;
        var s = _settings();
        var body = new FocusStateBody(s.DndToPhone ? _platform.GetDnd() : null, s.SilentToPhone ? _platform.GetMuted() : null);
        return body is { Dnd: null, Silent: null } ? Task.CompletedTask : session.SendAsync(FeatureTypes.FocusState, body);
    }

    private async Task OnRemoteStateAsync(PeerSession from, Envelope env)
    {
        var body = env.BodyAs<FocusStateBody>();
        var s = _settings();

        if (body.Dnd is { } dnd && s.DndFromPhone && _platform.GetDnd() != dnd)
        {
            _dndGuard.Remember(dnd);
            if (await _platform.SetDndAsync(dnd)) _lastDnd = dnd;
            else Warning?.Invoke("dnd");
        }
        if (body.Silent is { } silent && s.SilentFromPhone && _platform.GetMuted() != silent)
        {
            _muteGuard.Remember(silent);
            if (_platform.SetMuted(silent)) _lastMuted = silent;
        }

        // Keep other paired phones in step with the one that changed.
        foreach (var other in _host.Sessions.Where(x => x != from && x.Supports(Capabilities.Focus)))
            await other.SendAsync(FeatureTypes.FocusState, body);
    }

    public void Dispose() => _poll?.Dispose();
}
