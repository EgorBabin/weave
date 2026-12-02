using Weave.Core.Protocol;
using Weave.Core.Storage;

namespace Weave.Core.Net;

/// <summary>An authenticated, live connection to a paired device.</summary>
public sealed class PeerSession(PairedDevice device, IPeerChannel connection, HelloBody hello)
{
    public PairedDevice Device { get; } = device;
    public IPeerChannel Connection { get; } = connection;
    public HelloBody Hello { get; } = hello;
    public DateTimeOffset ConnectedAt { get; } = DateTimeOffset.UtcNow;

    public bool Supports(string capability) => Hello.Capabilities.Contains(capability);

    public Task SendAsync<T>(string type, T body, string? replyTo = null, CancellationToken ct = default) =>
        Connection.SendAsync(type, body, replyTo, ct);
}
