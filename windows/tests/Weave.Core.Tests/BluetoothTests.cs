using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Weave.Core.Net;
using Weave.Core.Protocol;
using Weave.Core.Security;

namespace Weave.Core.Tests;

/// <summary>The Bluetooth transport over a loopback socket pair: same auth, framing and session code as real RFCOMM.</summary>
public class BluetoothTests
{
    private static async Task<(NetworkStream Server, NetworkStream Client, IDisposable Cleanup)> PairAsync()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)l.LocalEndpoint).Port);
        var server = await l.AcceptTcpClientAsync();
        l.Stop();
        return (server.GetStream(), client.GetStream(), new Both(server, client));
    }

    private sealed class Both(TcpClient a, TcpClient b) : IDisposable
    {
        public void Dispose() { a.Dispose(); b.Dispose(); }
    }

    [Fact]
    public async Task PairsAndRunsSessionOverBluetoothFraming()
    {
        await using var h = HostHarness.Create();
        var (server, client, cleanup) = await PairAsync();
        using var _ = cleanup;
        using var phoneCert = X509CertificateLoader.LoadPkcs12(IdentityStore.Create("BT Phone"), null);
        var uri = h.Host.StartPairing();
        var started = new TaskCompletionSource<PeerSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Host.SessionStarted += session => started.TrySetResult(session);

        var hostSide = Task.Run(async () =>
        {
            var fp = await BluetoothAuth.AuthenticateClientAsync(server, h.Host.Certificate, CancellationToken.None);
            using var ch = new BluetoothChannel(server, "test-bt");
            await h.Host.RunChannelAsync(ch, fp, CancellationToken.None);
        });

        var hostFp = await BluetoothAuth.AuthenticateHostAsync(client, phoneCert, CancellationToken.None);
        Assert.Equal(uri.Fingerprint, hostFp); // phone pins the QR fingerprint, as with TLS
        using var phone = new BluetoothChannel(client, "test-host");

        var proof = PairingCrypto.ClientProof(Convert.FromHexString(uri.Secret), Fingerprint.Of(phoneCert), hostFp);
        await phone.SendAsync(MessageTypes.PairRequest, new PairRequestBody("bt-phone", "BT Phone", null, "android", null, "1.0.0", proof));
        Assert.Equal(MessageTypes.PairAccept, (await phone.ReceiveAsync(CancellationToken.None))!.Type);
        await phone.SendAsync(MessageTypes.Hello, new HelloBody("bt-phone", "BT Phone", "android", "1.0.0", 1, []));
        Assert.Equal(MessageTypes.Hello, (await phone.ReceiveAsync(CancellationToken.None))!.Type);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(h.Host.IsConnected("bt-phone"));
        Assert.Equal("bluetooth", h.Host.Sessions.Single().Connection.Transport);

        // Binary frames survive the framing intact.
        var blob = new byte[300_000];
        Random.Shared.NextBytes(blob);
        await h.Host.Sessions.Single().Connection.SendBinaryAsync(blob);
        var msg = await phone.ReceiveMessageAsync(CancellationToken.None);
        Assert.True(msg!.Value.IsBinary);
        Assert.Equal(blob, msg.Value.Binary.ToArray());

        await phone.CloseAsync(1000, "bye");
        await hostSide.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(h.Host.IsConnected("bt-phone"));
    }

    [Fact]
    public async Task RejectsClientThatDoesNotOwnItsCertificate()
    {
        await using var h = HostHarness.Create();
        var (server, client, cleanup) = await PairAsync();
        using var _ = cleanup;
        using var shown = X509CertificateLoader.LoadPkcs12(IdentityStore.Create("Victim"), null);
        using var actual = X509CertificateLoader.LoadPkcs12(IdentityStore.Create("Attacker"), null);
        var hostSide = BluetoothAuth.AuthenticateClientAsync(server, h.Host.Certificate, CancellationToken.None);

        // Present the victim's certificate but sign the host's nonce with another key.
        var hello = new System.Text.Json.Nodes.JsonObject
        {
            ["type"] = "bt.hello", ["cert"] = Convert.ToBase64String(shown.RawData), ["nonce"] = Convert.ToBase64String(new byte[32]),
        };
        await BluetoothChannel.WriteFrameAsync(client, BluetoothChannel.KindText, System.Text.Encoding.UTF8.GetBytes(hello.ToJsonString()), default);
        var reply = System.Text.Json.Nodes.JsonNode.Parse((await BluetoothChannel.ReadFrameAsync(client, default))!.Value.Payload)!;
        var hostNonce = Convert.FromBase64String((string)reply["nonce"]!);
        using var attackerKey = actual.GetECDsaPrivateKey()!;
        var sig = attackerKey.SignData([.. "weave-bt-v1|client|"u8.ToArray(), .. hostNonce], System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.DSASignatureFormat.Rfc3279DerSequence);
        var proof = new System.Text.Json.Nodes.JsonObject { ["type"] = "bt.proof", ["sig"] = Convert.ToBase64String(sig) };
        await BluetoothChannel.WriteFrameAsync(client, BluetoothChannel.KindText, System.Text.Encoding.UTF8.GetBytes(proof.ToJsonString()), default);

        await Assert.ThrowsAsync<ProtocolException>(() => hostSide);
    }
}
