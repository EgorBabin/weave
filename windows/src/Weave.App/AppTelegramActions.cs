using Weave.Core.Features;
using Weave.Core.Net;
using Weave.Core.Platform;
using Weave.Core.Protocol;

namespace Weave.App;

/// <summary>Connects the Telegram bot to this PC's real features.</summary>
public sealed class AppTelegramActions(App app) : ITelegramActions
{
    public string PcName => app.Host.Settings.Name;
    public void Power(string action) => app.Power.RunNow(action);
    public void SetTimer(string action, TimeSpan delay) => app.Power.Schedule(action, DateTimeOffset.UtcNow + delay);
    public void CancelTimer() => app.Power.Cancel();
    public PowerTimer? Timer => app.Power.Timer;
    public byte[]? Capture(string target) => Desktop.CaptureJpeg(target, 1920, 75)?.Jpeg;
    public IReadOnlyList<WindowInfo> Windows() => Desktop.ListWindows();
    public IReadOnlyList<PeerSession> Phones => [.. app.Host.Sessions];
    public BatteryStateBody? Battery(string deviceId) => app.PhoneInfo.Battery(deviceId);
    public Task RingAsync(PeerSession phone) => app.PhoneInfo.RingAsync(phone, true);
    public bool IsWatched => app.Remote.IsWatched;
}