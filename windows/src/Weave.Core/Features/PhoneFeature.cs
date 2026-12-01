using System.Collections.Concurrent;
using Weave.Core.Net;
using Weave.Core.Protocol;

namespace Weave.Core.Features;

/// <summary>Phone battery, "find my phone" and "open on phone" (PROTOCOL.md §11).</summary>
public sealed class PhoneFeature
{
    private readonly WeaveHost _host;
    private readonly ConcurrentDictionary<string, BatteryStateBody> _battery = new();

    public PhoneFeature(WeaveHost host)
    {
        _host = host;
        host.AddCapability(Capabilities2.Phone);
        host.RegisterHandler(PhoneTypes.BatteryState, OnBatteryAsync);
        host.SessionEnded += s => { _battery.TryRemove(s.Device.DeviceId, out _); BatteryChanged?.Invoke(s.Device.DeviceId, null); };
    }

    /// <summary>(deviceId, state or null when disconnected).</summary>
    public event Action<string, BatteryStateBody?>? BatteryChanged;

    /// <summary>Raised once when a phone drops to 20 % and again at 10 % while not charging.</summary>
    public event Action<string, int>? LowBattery;

    public BatteryStateBody? Battery(string deviceId) => _battery.TryGetValue(deviceId, out var b) ? b : null;

    public Task RingAsync(PeerSession s, bool ring) => s.SendAsync(PhoneTypes.Ring, new RingBody(ring));

    public Task OpenLinkAsync(PeerSession s, string url, string? text = null) => s.SendAsync(PhoneTypes.LinkOpen, new LinkOpenBody(url, text));

    private Task OnBatteryAsync(PeerSession s, Envelope e)
    {
        var b = e.BodyAs<BatteryStateBody>();
        _battery.TryGetValue(s.Device.DeviceId, out var old);
        _battery[s.Device.DeviceId] = b;
        BatteryChanged?.Invoke(s.Device.DeviceId, b);
        if (!b.Charging && old is { } o)
            foreach (var threshold in new[] { 20, 10 })
                if (o.Level > threshold && b.Level <= threshold) LowBattery?.Invoke(s.Device.Name, b.Level);
        return Task.CompletedTask;
    }
}
