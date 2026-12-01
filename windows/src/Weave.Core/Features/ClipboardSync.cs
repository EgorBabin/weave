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

    private readonly WeaveHost _host;
    private readonly IClipboardPlatform _platform;
    private readonly Func<bool> _enabled;
    private string? _lastAppliedHash;
    private string? _lastSentHash;

    public ClipboardSync(WeaveHost host, IClipboardPlatform platform, Func<bool> enabled)
    {
        _host = host;
        _platform = platform;
        _enabled = enabled;
        host.AddCapability(Capabilities.Clipboard);
        host.RegisterHandler(FeatureTypes.ClipboardSet, OnRemoteSetAsync);
        platform.Changed += c => _ = OnLocalChangedAsync(c);
    }

    public event Action<string>? Received; // device name

    internal async Task OnLocalChangedAsync(ClipContent content)
    {
        if (!_enabled() || content.Sensitive) return; // password managers mark their entries; never sync them
        if (content.Kind == "image" && (content.Png is null || content.Png.Length > MaxImageBytes)) return;
        var hash = content.Hash;
        if (hash == _lastAppliedHash || hash == _lastSentHash) return; // echo of what a phone just sent us
        _lastSentHash = hash;
        var body = new ClipboardSetBody(content.Kind, content.Text, content.Kind == "image" ? "image/png" : null,
            content.Png is { } png && content.Kind == "image" ? Convert.ToBase64String(png) : null, hash);
        await _host.BroadcastAsync(FeatureTypes.ClipboardSet, body, Capabilities.Clipboard);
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
        _platform.Set(content);
        Received?.Invoke(s.Device.Name);
        return Task.CompletedTask;
    }
}
