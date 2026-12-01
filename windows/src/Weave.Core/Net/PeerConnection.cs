using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using Weave.Core.Protocol;

namespace Weave.Core.Net;

/// <summary>A received WebSocket message: either a JSON envelope or a binary frame.</summary>
public readonly record struct PeerMessage(Envelope? Envelope, ReadOnlyMemory<byte> Binary)
{
    public bool IsBinary => Envelope is null;
}

/// <summary>Framing on top of a WebSocket: serialized sends, assembled messages.</summary>
public sealed class PeerConnection(WebSocket socket, string remote)
{
    private const int MaxMessage = 16 * 1024 * 1024;
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    public string Remote { get; } = remote;
    public WebSocketState State => socket.State;

    public Task SendAsync<T>(string type, T body, string? replyTo = null, CancellationToken ct = default) =>
        SendRawAsync(ProtocolJson.Serialize(type, body, replyTo), ct);

    public Task SendRawAsync(string json, CancellationToken ct = default) =>
        SendFrameAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, ct);

    public Task SendBinaryAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) =>
        SendFrameAsync(data, WebSocketMessageType.Binary, ct);

    private async Task SendFrameAsync(ReadOnlyMemory<byte> data, WebSocketMessageType type, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct);
        try
        {
            if (socket.State != WebSocketState.Open) throw new WebSocketException("Socket is not open");
            await socket.SendAsync(data, type, true, ct);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>Returns the next message, or null when the socket closed.</summary>
    public async Task<PeerMessage?> ReceiveMessageAsync(CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            using var ms = new MemoryStream();
            while (true)
            {
                var r = await socket.ReceiveAsync(buffer, ct);
                if (r.MessageType == WebSocketMessageType.Close) return null;
                ms.Write(buffer, 0, r.Count);
                if (ms.Length > MaxMessage) throw new ProtocolException("Message too large");
                if (!r.EndOfMessage) continue;
                if (r.MessageType == WebSocketMessageType.Binary) return new PeerMessage(null, ms.ToArray());
                return new PeerMessage(ProtocolJson.Parse(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length)), default);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Returns the next JSON message (skipping binary frames), or null when the socket closed.</summary>
    public async Task<Envelope?> ReceiveAsync(CancellationToken ct)
    {
        while (await ReceiveMessageAsync(ct) is { } m)
            if (m.Envelope is not null) return m.Envelope;
        return null;
    }

    public async Task CloseAsync(int code, string reason)
    {
        try
        {
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await socket.CloseOutputAsync((WebSocketCloseStatus)code, reason, cts.Token);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // Peer already gone.
        }
    }
}
