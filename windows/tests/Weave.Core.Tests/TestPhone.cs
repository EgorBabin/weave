using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Weave.Core.Protocol;
using Weave.Core.Security;
using Weave.Core.Storage;

namespace Weave.Core.Tests;

/// <summary>A started host plus a paired fake phone talking raw WebSocket, for feature tests.</summary>
public sealed class HostHarness : IAsyncDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "weave-tests", Guid.NewGuid().ToString("N"));
    public WeaveHost Host { get; }
    public int Port { get; }

    private HostHarness(WeaveHost host, int port, string dir)
    {
        Host = host;
        Port = port;
        Dir = dir;
    }

    public static HostHarness Create(Action<WeaveHost>? configure = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "weave-tests", Guid.NewGuid().ToString("N"));
        var l = new TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        JsonFile.Write(Path.Combine(dir, "settings.json"), new HostSettings { Name = "Test PC", Port = port });
        var host = new WeaveHost(dir, "0.0.0-test");
        configure?.Invoke(host);
        return new HostHarness(host, port, dir);
    }

    public Task StartAsync() => Host.StartAsync();

    /// <summary>Pairs a new fake phone and completes hello; returns the open socket.</summary>
    public async Task<TestPhone> PairPhoneAsync(params string[] capabilities)
    {
        var phone = new TestPhone(this);
        var uri = Host.StartPairing();
        await phone.ConnectAsync(uri.Fingerprint);
        var proof = PairingCrypto.ClientProof(Convert.FromHexString(uri.Secret), phone.Fingerprint, uri.Fingerprint);
        await phone.SendAsync(MessageTypes.PairRequest, new PairRequestBody("phone-1", "Test Phone", null, "android", null, "0.1.0", proof));
        Assert.Equal(MessageTypes.PairAccept, (await phone.ReceiveAsync()).Type);
        await phone.SendAsync(MessageTypes.Hello, new HelloBody("phone-1", "Test Phone", "android", "0.1.0", 1, capabilities));
        Assert.Equal(MessageTypes.Hello, (await phone.ReceiveAsync()).Type);
        return phone;
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        try { Directory.Delete(Dir, true); } catch (IOException) { }
    }
}

public sealed class TestPhone(HostHarness harness) : IDisposable
{
    private readonly X509Certificate2 _cert = X509CertificateLoader.LoadPkcs12(IdentityStore.Create("Test Phone"), null);
    public ClientWebSocket Socket { get; } = new();
    public string Fingerprint => Security.Fingerprint.Of(_cert);

    public async Task ConnectAsync(string pinnedHostFp)
    {
        Socket.Options.ClientCertificates = [_cert];
        Socket.Options.RemoteCertificateValidationCallback = (_, cert, _, _) =>
            cert is not null && Security.Fingerprint.Of(cert.GetRawCertData()) == pinnedHostFp;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await Socket.ConnectAsync(new Uri($"wss://127.0.0.1:{harness.Port}{WeaveHost.Path}"), cts.Token);
    }

    public Task SendAsync<T>(string type, T body, string? replyTo = null) =>
        Socket.SendAsync(Encoding.UTF8.GetBytes(ProtocolJson.Serialize(type, body, replyTo)), WebSocketMessageType.Text, true, CancellationToken.None);

    public Task SendBinaryAsync(byte[] data) =>
        Socket.SendAsync(data, WebSocketMessageType.Binary, true, CancellationToken.None);

    /// <summary>Next JSON message (binary frames are returned via <paramref name="binary"/> if given).</summary>
    public async Task<Envelope> ReceiveAsync(List<byte[]>? binary = null, int timeoutSeconds = 10)
    {
        var buf = new byte[512 * 1024];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        while (true)
        {
            using var ms = new MemoryStream();
            WebSocketReceiveResult r;
            do
            {
                r = await Socket.ReceiveAsync(buf, cts.Token);
                ms.Write(buf, 0, r.Count);
            } while (!r.EndOfMessage);
            if (r.MessageType == WebSocketMessageType.Binary) { binary?.Add(ms.ToArray()); continue; }
            if (r.MessageType == WebSocketMessageType.Close) throw new WebSocketException("closed");
            return ProtocolJson.Parse(Encoding.UTF8.GetString(ms.ToArray()));
        }
    }

    /// <summary>Receives until a message of the given type arrives (skipping others).</summary>
    public async Task<Envelope> ExpectAsync(string type, List<byte[]>? binary = null)
    {
        while (true)
        {
            var e = await ReceiveAsync(binary);
            if (e.Type == type) return e;
        }
    }

    public void Dispose()
    {
        Socket.Dispose();
        _cert.Dispose();
    }
}
