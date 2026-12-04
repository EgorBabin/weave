using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Weave.Core.Pairing;
using Weave.Core.Protocol;
using Weave.Core.Security;
using Weave.Core.Storage;

namespace Weave.Core.Tests;

/// <summary>Real Kestrel + TLS + WebSocket round trips against <see cref="WeaveHost"/>.</summary>
public sealed class HostIntegrationTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "weave-tests", Guid.NewGuid().ToString("N"));
    private readonly X509Certificate2 _phoneCert =
        X509CertificateLoader.LoadPkcs12(IdentityStore.Create("Test Phone"), null);
    private WeaveHost _host = null!;
    private int _port;

    public async Task InitializeAsync()
    {
        _port = FreePort();
        JsonFile.Write(Path.Combine(_dir, "settings.json"), new HostSettings { Name = "Test PC", Port = _port });
        _host = new WeaveHost(_dir, "0.0.0-test");
        _host.AddCapability("clipboard");
        await _host.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
        _phoneCert.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public async Task PairThenHello_ThenReconnectWithoutPairing()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _host.SessionStarted += _ => started.TrySetResult();
        var uri = _host.StartPairing();
        var phoneFp = Fingerprint.Of(_phoneCert);

        using (var ws = await ConnectAsync(uri.Fingerprint))
        {
            var proof = PairingCrypto.ClientProof(Convert.FromHexString(uri.Secret), phoneFp, uri.Fingerprint);
            await SendAsync(ws, MessageTypes.PairRequest,
                new PairRequestBody("phone-1", "Test Phone", "KM6", "android", "15", "0.1.0", proof));

            var accept = await ReceiveAsync(ws);
            Assert.Equal(MessageTypes.PairAccept, accept.Type);
            var body = accept.BodyAs<PairAcceptBody>();
            Assert.True(PairingCrypto.Verify(
                PairingCrypto.HostProof(Convert.FromHexString(uri.Secret), uri.Fingerprint, phoneFp), body.Proof));

            await SendHelloAndExpectReply(ws);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(_host.IsConnected("phone-1"));
        }

        Assert.Single(_host.Devices.All);
        Assert.Null(_host.ActivePairing); // single use

        // Second connection: pinned certificate, straight to hello.
        using var ws2 = await ConnectAsync(uri.Fingerprint);
        await SendHelloAndExpectReply(ws2);
    }

    [Fact]
    public async Task WrongProof_IsRejected()
    {
        var uri = _host.StartPairing();
        using var ws = await ConnectAsync(uri.Fingerprint);
        await SendAsync(ws, MessageTypes.PairRequest,
            new PairRequestBody("phone-1", "Evil", null, "android", null, "0.1.0", new string('0', 64)));

        var reject = await ReceiveAsync(ws);
        Assert.Equal(MessageTypes.PairReject, reject.Type);
        Assert.Equal("bad_proof", reject.BodyAs<PairRejectBody>().Reason);
        Assert.Empty(_host.Devices.All);
    }

    [Fact]
    public async Task UnpairedCertificate_WithoutPairingSession_IsClosed()
    {
        using var ws = await ConnectAsync(_host.Fingerprint);
        await SendAsync(ws, MessageTypes.Hello, new HelloBody("x", "x", "android", "0", 1, []));
        var buf = new byte[1024];
        var r = await ws.ReceiveAsync(buf, CancellationToken.None);
        Assert.Equal(WebSocketMessageType.Close, r.MessageType);
        Assert.Equal(CloseCodes.NotPaired, (int)ws.CloseStatus!);
    }

    [Fact]
    public async Task Dispose_WithConnectedPhone_IsFast()
    {
        var uri = _host.StartPairing();
        var phoneFp = Fingerprint.Of(_phoneCert);
        using var ws = await ConnectAsync(uri.Fingerprint);
        await SendAsync(ws, MessageTypes.PairRequest, new PairRequestBody("phone-1", "Test Phone", null, "android", null,
            "0.1.0", PairingCrypto.ClientProof(Convert.FromHexString(uri.Secret), phoneFp, uri.Fingerprint)));
        await ReceiveAsync(ws);
        await SendHelloAndExpectReply(ws);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await _host.DisposeAsync();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"Dispose took {sw.Elapsed}");
        _host = new WeaveHost(_dir, "0.0.0-test"); // DisposeAsync in teardown needs a live instance
    }

    private async Task SendHelloAndExpectReply(ClientWebSocket ws)
    {
        await SendAsync(ws, MessageTypes.Hello, new HelloBody("phone-1", "Test Phone", "android", "0.1.0", 1, ["clipboard"]));
        var hello = await ReceiveAsync(ws);
        Assert.Equal(MessageTypes.Hello, hello.Type);
        var hb = hello.BodyAs<HelloBody>();
        Assert.Equal("Test PC", hb.Name);
        Assert.Contains("clipboard", hb.Capabilities);
    }

    private async Task<ClientWebSocket> ConnectAsync(string pinnedHostFp)
    {
        var ws = new ClientWebSocket();
        ws.Options.ClientCertificates = [_phoneCert];
        ws.Options.RemoteCertificateValidationCallback = (_, cert, _, _) =>
            cert is not null && Fingerprint.Of(cert.GetRawCertData()) == pinnedHostFp;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await ws.ConnectAsync(new Uri($"wss://127.0.0.1:{_port}{WeaveHost.Path}"), cts.Token);
        return ws;
    }

    private static Task SendAsync<T>(ClientWebSocket ws, string type, T body) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(ProtocolJson.Serialize(type, body)), WebSocketMessageType.Text, true,
            CancellationToken.None);

    private static async Task<Envelope> ReceiveAsync(ClientWebSocket ws)
    {
        var buf = new byte[64 * 1024];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var r = await ws.ReceiveAsync(buf, cts.Token);
        Assert.Equal(WebSocketMessageType.Text, r.MessageType);
        return ProtocolJson.Parse(Encoding.UTF8.GetString(buf, 0, r.Count));
    }

    private static int FreePort()
    {
        var l = new TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}
