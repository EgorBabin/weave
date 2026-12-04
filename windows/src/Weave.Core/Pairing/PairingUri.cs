using System.Security.Cryptography;

namespace Weave.Core.Pairing;

/// <summary>Contents of the pairing QR code (PROTOCOL.md §4).</summary>
public sealed record PairingUri(
    int Version,
    string HostId,
    string Name,
    IReadOnlyList<string> Hosts,
    int Port,
    string Fingerprint,
    string Secret)
{
    public override string ToString() =>
        $"weave://pair?v={Version}&id={Uri.EscapeDataString(HostId)}&n={Uri.EscapeDataString(Name)}" +
        $"&h={string.Join(',', Hosts.Select(Uri.EscapeDataString))}&p={Port}&fp={Fingerprint}&s={Secret}";

    public static PairingUri Parse(string uri)
    {
        const string prefix = "weave://pair?";
        if (!uri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new FormatException("Not a Weave pairing URI");

        var q = uri[prefix.Length..]
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => p[0], p => p.Length > 1 ? Uri.UnescapeDataString(p[1]) : "");

        string Req(string k) => q.TryGetValue(k, out var v) && v.Length > 0 ? v : throw new FormatException($"Missing '{k}'");

        return new PairingUri(
            int.Parse(Req("v")),
            Req("id"),
            Req("n"),
            (q.TryGetValue("h", out var hosts) ? hosts : throw new FormatException("Missing 'h'")).Split(',', StringSplitOptions.RemoveEmptyEntries),
            int.Parse(Req("p")),
            Req("fp").ToLowerInvariant(),
            Req("s").ToLowerInvariant());
    }
}

/// <summary>A one-time pairing window opened from the host UI.</summary>
public sealed class PairingSession
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly TimeProvider _time;
    private int _used;

    public PairingSession(TimeProvider? time = null, byte[]? secret = null)
    {
        _time = time ?? TimeProvider.System;
        Secret = secret ?? RandomNumberGenerator.GetBytes(16);
        ExpiresAt = _time.GetUtcNow() + Lifetime;
    }

    public byte[] Secret { get; }
    public string SecretHex => Convert.ToHexStringLower(Secret);
    public DateTimeOffset ExpiresAt { get; }
    public bool IsExpired => _time.GetUtcNow() >= ExpiresAt;
    public bool IsUsed => Volatile.Read(ref _used) == 1;
    public bool IsActive => !IsExpired && !IsUsed;

    /// <summary>Marks the session as consumed. Returns false if it was already used.</summary>
    public bool TryConsume() => Interlocked.Exchange(ref _used, 1) == 0;
}
