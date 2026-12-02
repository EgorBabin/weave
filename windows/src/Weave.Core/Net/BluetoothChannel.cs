using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Weave.Core.Protocol;
using Weave.Core.Security;

namespace Weave.Core.Net;

/// <summary>
/// Message framing over a Bluetooth RFCOMM byte stream (PROTOCOL.md §13):
/// <c>[kind:1][length:4 BE][payload]</c>, kind 1 = JSON text, 2 = binary, 3 = close, 4 = ping, 5 = pong.
/// The link itself is encrypted by Bluetooth (secure RFCOMM between bonded devices); peers are authenticated
/// with <see cref="BluetoothAuth"/> before any protocol message.
/// </summary>
public sealed class BluetoothChannel : IPeerChannel, IDisposable
{
    public const byte KindText = 1, KindBinary = 2, KindClose = 3, KindPing = 4, KindPong = 5;
    private const int MaxFrame = 16 * 1024 * 1024;
    public static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private readonly Stream _stream;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private long _lastReceived = Environment.TickCount64;
    private int _closed;

    public BluetoothChannel(Stream stream, string remote)
    {
        _stream = stream;
        Remote = remote;
        _ = Task.Run(KeepAliveAsync);
    }

    public string Remote { get; }
    public string Transport => "bluetooth";

    public Task SendRawAsync(string json, CancellationToken ct = default) => SendFrameAsync(KindText, Encoding.UTF8.GetBytes(json), ct);

    public Task SendBinaryAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) => SendFrameAsync(KindBinary, data, ct);

    public async Task<PeerMessage?> ReceiveMessageAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        while (true)
        {
            var (kind, payload) = await ReadFrameAsync(_stream, linked.Token).ConfigureAwait(false) ?? (KindClose, Array.Empty<byte>());
            Interlocked.Exchange(ref _lastReceived, Environment.TickCount64);
            switch (kind)
            {
                case KindText: return new PeerMessage(ProtocolJson.Parse(Encoding.UTF8.GetString(payload)), default);
                case KindBinary: return new PeerMessage(null, payload);
                case KindPing: _ = SendFrameAsync(KindPong, ReadOnlyMemory<byte>.Empty, CancellationToken.None).ContinueWith(_ => { }); break;
                case KindPong: break;
                case KindClose: Dispose(); return null;
                default: throw new ProtocolException($"Unknown Bluetooth frame kind {kind}");
            }
        }
    }

    public async Task CloseAsync(int code, string reason)
    {
        try
        {
            var body = new byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(body, (ushort)code);
            await SendFrameAsync(KindClose, body, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception e) when (e is WebSocketException or TimeoutException or ObjectDisposedException) { }
        Dispose();
    }

    private async Task SendFrameAsync(byte kind, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        if (Volatile.Read(ref _closed) == 1) throw new WebSocketException(WebSocketError.InvalidState, "Bluetooth channel closed");
        await _sendLock.WaitAsync(ct);
        try
        {
            await WriteFrameAsync(_stream, kind, payload, ct);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            Dispose();
            throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely, e.Message, e);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task KeepAliveAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                await Task.Delay(PingInterval, _cts.Token);
                if (Environment.TickCount64 - Interlocked.Read(ref _lastReceived) > Timeout.TotalMilliseconds)
                {
                    Log.Info($"Bluetooth peer {Remote} silent for {Timeout.TotalSeconds:0} s, closing");
                    Dispose();
                    return;
                }
                await SendFrameAsync(KindPing, ReadOnlyMemory<byte>.Empty, _cts.Token);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException) { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1) return;
        _cts.Cancel();
        try { _stream.Dispose(); } catch (IOException) { }
    }

    // ---------------- Framing (shared with the auth handshake) ----------------

    internal static async Task WriteFrameAsync(Stream s, byte kind, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        var header = new byte[5];
        header[0] = kind;
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(1), payload.Length);
        await s.WriteAsync(header, ct);
        if (!payload.IsEmpty) await s.WriteAsync(payload, ct);
        await s.FlushAsync(ct);
    }

    /// <summary>Reads one frame; null at end of stream. I/O errors become <see cref="WebSocketException"/>.</summary>
    internal static async Task<(byte Kind, byte[] Payload)?> ReadFrameAsync(Stream s, CancellationToken ct)
    {
        try
        {
            var header = new byte[5];
            if (!await ReadExactAsync(s, header, ct)) return null;
            var len = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1));
            if (len < 0 || len > MaxFrame) throw new ProtocolException($"Bad Bluetooth frame length {len}");
            var payload = new byte[len];
            if (len > 0 && !await ReadExactAsync(s, payload, ct)) return null;
            return (header[0], payload);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely, e.Message, e);
        }
    }

    private static async Task<bool> ReadExactAsync(Stream s, byte[] buffer, CancellationToken ct)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await s.ReadAsync(buffer.AsMemory(read), ct);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }
}

/// <summary>
/// Mutual authentication over Bluetooth with the same identities as pairing (PROTOCOL.md §13):
/// each side sends its certificate and a random nonce, and signs the other side's nonce (ECDSA P-256, SHA-256, DER).
/// The resulting fingerprints are then checked against the pinned ones, exactly like TLS on the LAN.
/// </summary>
public static class BluetoothAuth
{
    private static readonly byte[] HostLabel = "weave-bt-v1|host|"u8.ToArray();
    private static readonly byte[] ClientLabel = "weave-bt-v1|client|"u8.ToArray();

    /// <summary>Host side. Returns the client's certificate fingerprint once it proved it owns the key.</summary>
    public static async Task<string> AuthenticateClientAsync(Stream s, X509Certificate2 hostCert, CancellationToken ct)
    {
        var hello = await ReadJsonAsync(s, ct);
        if ((string?)hello["type"] != "bt.hello") throw new ProtocolException("expected bt.hello");
        using var clientCert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String((string)hello["cert"]!));
        var clientNonce = Convert.FromBase64String((string)hello["nonce"]!);
        if (clientNonce.Length < 16) throw new ProtocolException("nonce too short");

        var hostNonce = RandomNumberGenerator.GetBytes(32);
        using var hostKey = hostCert.GetECDsaPrivateKey() ?? throw new InvalidOperationException("host key missing");
        await WriteJsonAsync(s, new JsonObject
        {
            ["type"] = "bt.hello",
            ["cert"] = Convert.ToBase64String(hostCert.RawData),
            ["nonce"] = Convert.ToBase64String(hostNonce),
            ["sig"] = Convert.ToBase64String(hostKey.SignData(Concat(HostLabel, clientNonce), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)),
        }, ct);

        var proof = await ReadJsonAsync(s, ct);
        if ((string?)proof["type"] != "bt.proof") throw new ProtocolException("expected bt.proof");
        using var clientKey = clientCert.GetECDsaPublicKey() ?? throw new ProtocolException("client certificate is not ECDSA");
        var ok = clientKey.VerifyData(Concat(ClientLabel, hostNonce), Convert.FromBase64String((string)proof["sig"]!),
            HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        if (!ok) throw new ProtocolException("bad client signature");
        return Fingerprint.Of(clientCert);
    }

    /// <summary>Client side (used by tests and by any Windows client). Returns the host fingerprint.</summary>
    public static async Task<string> AuthenticateHostAsync(Stream s, X509Certificate2 clientCert, CancellationToken ct)
    {
        var nonce = RandomNumberGenerator.GetBytes(32);
        await WriteJsonAsync(s, new JsonObject
        {
            ["type"] = "bt.hello", ["cert"] = Convert.ToBase64String(clientCert.RawData), ["nonce"] = Convert.ToBase64String(nonce),
        }, ct);
        var reply = await ReadJsonAsync(s, ct);
        using var hostCert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String((string)reply["cert"]!));
        using var hostKey = hostCert.GetECDsaPublicKey()!;
        if (!hostKey.VerifyData(Concat(HostLabel, nonce), Convert.FromBase64String((string)reply["sig"]!), HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence))
            throw new ProtocolException("bad host signature");
        using var key = clientCert.GetECDsaPrivateKey()!;
        var hostNonce = Convert.FromBase64String((string)reply["nonce"]!);
        await WriteJsonAsync(s, new JsonObject
        {
            ["type"] = "bt.proof",
            ["sig"] = Convert.ToBase64String(key.SignData(Concat(ClientLabel, hostNonce), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)),
        }, ct);
        return Fingerprint.Of(hostCert);
    }

    private static byte[] Concat(byte[] a, byte[] b)
    {
        var r = new byte[a.Length + b.Length];
        a.CopyTo(r, 0);
        b.CopyTo(r, a.Length);
        return r;
    }

    private static Task WriteJsonAsync(Stream s, JsonObject o, CancellationToken ct) =>
        BluetoothChannel.WriteFrameAsync(s, BluetoothChannel.KindText, Encoding.UTF8.GetBytes(o.ToJsonString()), ct);

    private static async Task<JsonNode> ReadJsonAsync(Stream s, CancellationToken ct)
    {
        var frame = await BluetoothChannel.ReadFrameAsync(s, ct) ?? throw new ProtocolException("closed during auth");
        if (frame.Kind != BluetoothChannel.KindText) throw new ProtocolException("expected text frame");
        try { return JsonNode.Parse(frame.Payload) ?? throw new ProtocolException("empty auth message"); }
        catch (JsonException e) { throw new ProtocolException(e.Message); }
    }
}
