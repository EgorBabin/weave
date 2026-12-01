using System.Security.Cryptography;
using System.Text;
using Weave.Core.Net;
using Weave.Core.Protocol;

namespace Weave.Core.Features;

/// <summary>Clipboard content in a platform-neutral shape.</summary>
public sealed record ClipContent(string Kind, string? Text, byte[]? Png, bool Sensitive)
{
    public string Hash => Convert.ToHexStringLower(SHA256.HashData(Kind == "text" ? Encoding.UTF8.GetBytes(Text ?? "") : Png ?? []));
}

/// <summary>The OS clipboard (WPF implementation lives in Weave.App).</summary>
public interface IClipboardPlatform
{
    event Action<ClipContent>? Changed;
    void Set(ClipContent content);
}

/// <summary>Clipboard sync: PC → phones automatically, phone → PC on demand (PROTOCOL.md §7).</summary>
public sealed class ClipboardSync
{
    public const int MaxImageBytes = 4 * 1024 * 1024;
    public static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(10);

    private readonly WeaveHost _host;
    private readonly IClipboardPlatform _platform;
    private readonly Func<bool> _enabled;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private string? _lastAppliedHash;
    private (ClipboardSetBody Body, DateTimeOffset At)? _latest;
    private readonly Dictionary<string, string> _deliveredTo = []; // deviceId → last hash it has

    public ClipboardSync(WeaveHost host, IClipboardPlatform platform, Func<bool> enabled, TimeProvider? time = null)
    {
        _host = host;
        _platform = platform;
        _enabled = enabled;
        _time = time ?? TimeProvider.System;
        host.AddCapability(Capabilities.Clipboard);
        host.RegisterHandler(FeatureTypes.ClipboardSet, OnRemoteSetAsync);
        // A phone that was asleep/frozen gets the latest copy as soon as it reconnects, like Universal Clipboard.
        host.SessionStarted += s => _ = DeliverLatestAsync(s);
        platform.Changed += c => _ = OnLocalChangedAsync(c);
    }

    public event Action<string>? Received; // device name

    internal async Task OnLocalChangedAsync(ClipContent content)
    {
        if (!_enabled()) return;
        if (content.Sensitive) { Log.Info("Clipboard: sensitive content, not synced"); return; } // password managers
        if (content.Kind == "image" && (content.Png is null || content.Png.Length > MaxImageBytes)) return;
        var hash = content.Hash;
        if (hash == _lastAppliedHash) return; // echo of what a phone just sent us
        var body = new ClipboardSetBody(content.Kind, content.Text, content.Kind == "image" ? "image/png" : null,
            content.Kind == "image" && content.Png is { } png ? Convert.ToBase64String(png) : null, hash);
        lock (_lock) _latest = (body, _time.GetUtcNow());
        foreach (var s in _host.Sessions) await DeliverLatestAsync(s);
    }

    private async Task DeliverLatestAsync(PeerSession s)
    {
        ClipboardSetBody body;
        lock (_lock)
        {
            if (!_enabled() || !s.Supports(Capabilities.Clipboard) || _latest is not { } latest) return;
            if (_time.GetUtcNow() - latest.At > PendingLifetime) return;
            if (_deliveredTo.TryGetValue(s.Device.DeviceId, out var had) && had == latest.Body.Hash) return;
            _deliveredTo[s.Device.DeviceId] = latest.Body.Hash;
            body = latest.Body;
        }
        try
        {
            await s.SendAsync(FeatureTypes.ClipboardSet, body);
            Log.Info($"Clipboard: {body.Kind} → {s.Device.Name}");
        }
        catch (Exception e) when (e is System.Net.WebSockets.WebSocketException or OperationCanceledException)
        {
            lock (_lock) _deliveredTo.Remove(s.Device.DeviceId); // retry on next connect
        }
    }
    private Task OnRemoteSetAsync(PeerSession s, Envelope e)
    {
        if (!_enabled()) return Task.CompletedTask;
        var b = e.BodyAs<ClipboardSetBody>();
        ClipContent content = b.Kind switch
        {
            "text" when b.Text is not null => new ClipContent("text", b.Text, null, b.Sensitive),
            "image" when b.Data is not null => new ClipContent("image", null, Convert.FromBase64String(b.Data), b.Sensitive),
            _ => throw new ProtocolException("bad clipboard.set"),
        };
        _lastAppliedHash = content.Hash;
        lock (_lock) _deliveredTo[s.Device.DeviceId] = content.Hash; // the sender obviously has it
        _platform.Set(content);
        Log.Info($"Clipboard: {content.Kind} ← {s.Device.Name}");
        Received?.Invoke(s.Device.Name);
        return Task.CompletedTask;
    }
}
