using System.Net;
using System.Text.Json;
using Weave.Core.Net;
using Weave.Core.Pairing;
using Weave.Core.Protocol;
using Weave.Core.Security;

namespace Weave.Core.Tests;

public class ProtocolTests
{
    private static readonly JsonElement Vectors =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "vectors", "pairing.json"))).RootElement;

    private static string V(string name) => Vectors.GetProperty(name).GetString()!;

    [Fact]
    public void PairingProofs_MatchSharedVectors()
    {
        var secret = Convert.FromHexString(V("secret"));
        Assert.Equal(V("clientProof"), PairingCrypto.ClientProof(secret, V("clientFp"), V("hostFp")));
        Assert.Equal(V("hostProof"), PairingCrypto.HostProof(secret, V("hostFp"), V("clientFp")));
    }

    [Fact]
    public void Verify_RejectsWrongAndMalformedProofs()
    {
        Assert.True(PairingCrypto.Verify(V("clientProof"), V("clientProof").ToUpperInvariant()));
        Assert.False(PairingCrypto.Verify(V("clientProof"), V("hostProof")));
        Assert.False(PairingCrypto.Verify(V("clientProof"), "not-hex"));
    }

    [Fact]
    public void PairingUri_ParsesVectorAndRoundTrips()
    {
        var parsed = PairingUri.Parse(V("qrUri"));
        var expected = Vectors.GetProperty("qrParsed");
        Assert.Equal(expected.GetProperty("hostId").GetString(), parsed.HostId);
        Assert.Equal(expected.GetProperty("name").GetString(), parsed.Name);
        Assert.Equal(["192.168.0.179", "100.101.102.103"], parsed.Hosts);
        Assert.Equal(47800, parsed.Port);
        Assert.Equal(V("hostFp"), parsed.Fingerprint);
        Assert.Equal(V("secret"), parsed.Secret);
        Assert.Equal(V("qrUri"), parsed.ToString());
    }

    [Theory]
    [InlineData("https://example.com")]
    [InlineData("weave://pair?v=1&id=x")]
    public void PairingUri_RejectsInvalid(string uri) => Assert.Throws<FormatException>(() => PairingUri.Parse(uri));

    [Fact]
    public void BluetoothOnlyPairingCodeRoundTrips()
    {
        var pc = PairingUri.Parse(V("qrUri")) with { Hosts = [] };
        var parsed = PairingUri.Parse(pc.ToString());
        Assert.Empty(parsed.Hosts);
        Assert.Equal(pc.Fingerprint, parsed.Fingerprint);
        Assert.Equal(pc.Secret, parsed.Secret);
    }

    [Fact]
    public void Envelopes_ParseVectorsAndIgnoreUnknownFields()
    {
        foreach (var e in Vectors.GetProperty("envelopes").EnumerateArray())
        {
            var env = ProtocolJson.Parse(e.GetProperty("json").GetString()!);
            Assert.Equal(1, env.V);
            Assert.Equal(e.GetProperty("type").GetString(), env.Type);
            Assert.Equal(e.GetProperty("id").GetString(), env.Id);
            var replyTo = e.GetProperty("replyTo");
            Assert.Equal(replyTo.ValueKind == JsonValueKind.Null ? null : replyTo.GetString(), env.ReplyTo);
        }
    }

    [Fact]
    public void Envelope_SerializeRoundTrip()
    {
        var hello = new HelloBody("d1", "PC", "windows", "0.1.0", 1, ["clipboard"]);
        var json = ProtocolJson.Serialize(MessageTypes.Hello, hello, replyTo: "r1", id: "m1");
        var env = ProtocolJson.Parse(json);
        Assert.Equal("m1", env.Id);
        Assert.Equal("r1", env.ReplyTo);
        Assert.Equal(hello.Capabilities, env.BodyAs<HelloBody>().Capabilities);
        Assert.Contains("\"deviceId\":\"d1\"", json); // camelCase on the wire
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"v\":1,\"id\":\"x\"}")]
    public void Envelope_RejectsMalformed(string json) => Assert.Throws<ProtocolException>(() => ProtocolJson.Parse(json));

    [Fact]
    public void PairingSession_ExpiresAndIsSingleUse()
    {
        var time = new ManualTime(DateTimeOffset.Parse("2026-12-01T10:00:00Z"));
        var s = new PairingSession(time);
        Assert.True(s.IsActive);
        Assert.True(s.TryConsume());
        Assert.False(s.TryConsume());
        Assert.False(s.IsActive);

        var s2 = new PairingSession(time);
        time.Now += PairingSession.Lifetime;
        Assert.True(s2.IsExpired);
    }

    [Theory]
    [InlineData("192.168.0.179", true, 0)]
    [InlineData("10.0.0.5", false, 1)]
    [InlineData("100.101.102.103", false, 2)]
    [InlineData("198.18.0.1", false, -1)]
    [InlineData("169.254.1.1", true, -1)]
    [InlineData("8.8.8.8", true, -1)]
    public void NetworkInfo_RanksAddresses(string ip, bool gateway, int rank) =>
        Assert.Equal(rank, NetworkInfo.Rank(IPAddress.Parse(ip), gateway));

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
