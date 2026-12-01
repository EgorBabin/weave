using System.Security.Cryptography;
using Microsoft.Extensions.Time.Testing;
using Weave.Core.Features;
using Weave.Core.Protocol;

namespace Weave.Core.Tests;

public class FeatureTests
{
    private sealed class FakeFocus : IFocusPlatform
    {
        public bool Dnd;
        public bool Muted;
        public int DndSets;
        public bool? GetDnd() => Dnd;
        public Task<bool> SetDndAsync(bool on) { Dnd = on; DndSets++; return Task.FromResult(true); }
        public bool? GetMuted() => Muted;
        public bool SetMuted(bool muted) { Muted = muted; return true; }
    }

    private sealed class FakePower : IPowerPlatform
    {
        public List<string> Ran { get; } = [];
        public void Run(string action) => Ran.Add(action);
    }

    [Fact]
    public async Task Focus_AppliesRemoteState_DoesNotEcho_AndReportsLocalChanges()
    {
        var platform = new FakeFocus();
        FocusSync? focus = null;
        await using var h = HostHarness.Create(host => focus = new FocusSync(host, platform, () => new FocusSettings(), startPolling: false));
        await h.StartAsync();
        using var phone = await h.PairPhoneAsync(Capabilities.Focus);
        var initial = await phone.ExpectAsync(FeatureTypes.FocusState); // state right after hello
        Assert.False(initial.BodyAs<FocusStateBody>().Dnd);

        // Phone turns DND on → PC applies it.
        await phone.SendAsync(FeatureTypes.FocusState, new FocusStateBody(true, true));
        await WaitUntil(() => platform.Dnd && platform.Muted);

        // The poll sees the change we applied ourselves: it must not be sent back.
        await focus!.PollAsync();
        // User turns DND off on the PC → phone hears about it (and nothing else came before it).
        platform.Dnd = false;
        await focus.PollAsync();
        var msg = await phone.ReceiveAsync();
        Assert.Equal(FeatureTypes.FocusState, msg.Type);
        Assert.Equal(false, msg.BodyAs<FocusStateBody>().Dnd);
        Assert.Null(msg.BodyAs<FocusStateBody>().Silent);
    }

    [Fact]
    public void EchoGuard_ExpiresAfterWindow()
    {
        var time = new FakeTimeProvider();
        var g = new EchoGuard(time, TimeSpan.FromSeconds(5));
        g.Remember(true);
        Assert.True(g.IsEcho(true));
        Assert.False(g.IsEcho(false));
        time.Advance(TimeSpan.FromSeconds(6));
        Assert.False(g.IsEcho(true));
    }

    [Fact]
    public async Task PowerTimer_WarnsThenFires_AndCanBeCancelled()
    {
        var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-01T20:00:00Z"));
        var platform = new FakePower();
        await using var h = HostHarness.Create();
        using var power = new PowerControl(h.Host, platform, time);
        PowerTimer? warned = null;
        power.TimerWarning += t => warned = t;

        power.Schedule("shutdown", time.GetUtcNow().AddMinutes(10));
        time.Advance(TimeSpan.FromMinutes(8));
        Assert.Null(warned);
        time.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));
        Assert.Equal("shutdown", warned?.Action);
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(["shutdown"], platform.Ran);
        Assert.Null(power.Timer);

        power.Schedule("sleep", time.GetUtcNow().AddMinutes(5));
        power.Cancel();
        time.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(["shutdown"], platform.Ran);
        Assert.Throws<ArgumentException>(() => power.Schedule("lock", time.GetUtcNow()));
    }

    [Fact]
    public async Task Files_PhoneToPc_ArrivesIntact()
    {
        var folder = Path.Combine(Path.GetTempPath(), "weave-tests", "recv-" + Guid.NewGuid().ToString("N"));
        FileTransfer? files = null;
        await using var h = HostHarness.Create(host => files = new FileTransfer(host, () => folder));
        await h.StartAsync();
        using var phone = await h.PairPhoneAsync(Capabilities.Files);

        var data = RandomNumberGenerator.GetBytes(600_000); // 3 chunks
        var id = Guid.NewGuid().ToString();
        await phone.SendAsync(FeatureTypes.FileOffer, new FileOfferBody(id,
            [new FileMeta("photo.jpg", data.Length, "image/jpeg"), new FileMeta("empty.txt", 0, "text/plain")]));
        Assert.Equal(id, (await phone.ExpectAsync(FeatureTypes.FileAccept)).BodyAs<FileTransferRef>().TransferId);

        for (var off = 0; off < data.Length; off += BinaryFrame.MaxPayload)
            await phone.SendBinaryAsync(BinaryFrame.Encode(id, 0, data.AsSpan(off, Math.Min(BinaryFrame.MaxPayload, data.Length - off))));
        await phone.SendAsync(FeatureTypes.FileEnd, new FileEndBody(id, 0, Convert.ToHexStringLower(SHA256.HashData(data))));
        await phone.SendAsync(FeatureTypes.FileEnd, new FileEndBody(id, 1, Convert.ToHexStringLower(SHA256.HashData([]))));

        var done = (await phone.ExpectAsync(FeatureTypes.FileDone)).BodyAs<FileDoneBody>();
        Assert.True(done.Ok, done.Reason);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(folder, "photo.jpg")));
        Assert.Equal(0, new FileInfo(Path.Combine(folder, "empty.txt")).Length);
        Assert.Empty(Directory.GetFiles(folder, "*.part", SearchOption.AllDirectories));
        Directory.Delete(folder, true);
    }

    [Fact]
    public async Task Files_CorruptHash_IsRejectedAndPartialDeleted()
    {
        var folder = Path.Combine(Path.GetTempPath(), "weave-tests", "recv-" + Guid.NewGuid().ToString("N"));
        await using var h = HostHarness.Create(host => _ = new FileTransfer(host, () => folder));
        await h.StartAsync();
        using var phone = await h.PairPhoneAsync(Capabilities.Files);

        var id = Guid.NewGuid().ToString();
        await phone.SendAsync(FeatureTypes.FileOffer, new FileOfferBody(id, [new FileMeta("a.bin", 3, null)]));
        await phone.ExpectAsync(FeatureTypes.FileAccept);
        await phone.SendBinaryAsync(BinaryFrame.Encode(id, 0, [1, 2, 3]));
        await phone.SendAsync(FeatureTypes.FileEnd, new FileEndBody(id, 0, new string('0', 64)));

        var done = (await phone.ExpectAsync(FeatureTypes.FileDone)).BodyAs<FileDoneBody>();
        Assert.False(done.Ok);
        Assert.Equal("corrupt", done.Reason);
        Assert.Empty(Directory.GetFiles(folder));
        Directory.Delete(folder, true);
    }

    [Fact]
    public async Task Files_PcToPhone_StreamsChunksAndCompletes()
    {
        FileTransfer? files = null;
        await using var h = HostHarness.Create(host => files = new FileTransfer(host, Path.GetTempPath));
        await h.StartAsync();
        using var phone = await h.PairPhoneAsync(Capabilities.Files);

        var src = Path.Combine(h.Dir, "doc.pdf");
        var data = RandomNumberGenerator.GetBytes(300_000);
        File.WriteAllBytes(src, data);
        var info = files!.Send(h.Host.Sessions.Single(), [src]);

        var offer = (await phone.ExpectAsync(FeatureTypes.FileOffer)).BodyAs<FileOfferBody>();
        Assert.Equal("doc.pdf", offer.Files[0].Name);
        Assert.Equal("application/pdf", offer.Files[0].Mime);
        await phone.SendAsync(FeatureTypes.FileAccept, new FileTransferRef(offer.TransferId));

        var chunks = new List<byte[]>();
        var end = (await phone.ExpectAsync(FeatureTypes.FileEnd, chunks)).BodyAs<FileEndBody>();
        var received = chunks.SelectMany(c =>
        {
            Assert.True(BinaryFrame.TryDecode(c, out var id, out var index, out var payload));
            Assert.Equal(offer.TransferId, id);
            Assert.Equal(0, index);
            return payload.ToArray();
        }).ToArray();
        Assert.Equal(data, received);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(data)), end.Sha256);

        await phone.SendAsync(FeatureTypes.FileDone, new FileDoneBody(offer.TransferId, true));
        await WaitUntil(() => info.State == TransferState.Done);
    }

    [Fact]
    public void BinaryFrame_RoundTripsAndUsesTextualUuidOrder()
    {
        var id = "00112233-4455-6677-8899-aabbccddeeff";
        var frame = BinaryFrame.Encode(id, 7, [9, 8, 7]);
        Assert.Equal(new byte[] { 0x01, 0x00, 0x11, 0x22, 0x33 }, frame[..5]);
        Assert.Equal(new byte[] { 0, 0, 0, 7 }, frame[17..21]);
        Assert.True(BinaryFrame.TryDecode(frame, out var back, out var index, out var payload));
        Assert.Equal(id, back);
        Assert.Equal(7, index);
        Assert.Equal(new byte[] { 9, 8, 7 }, payload.ToArray());
    }

    [Theory]
    [InlineData("../../evil.exe", "evil.exe")]
    [InlineData("C:\\Windows\\a:b.txt", "a_b.txt")]
    [InlineData(".hidden", "hidden")]
    [InlineData("", "file")]
    public void SafeName_StripsPathsAndInvalidChars(string input, string expected) =>
        Assert.Equal(expected, FileTransfer.SafeName(input));

    private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException();
            await Task.Delay(20);
        }
    }
}
