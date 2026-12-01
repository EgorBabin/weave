namespace Weave.Core.Protocol;

public static class Capabilities2
{
    public const string Phone = "phone";
    public const string Remote = "remote";
}

public static class PhoneTypes
{
    public const string BatteryState = "battery.state";
    public const string Ring = "phone.ring";
    public const string LinkOpen = "link.open";
    public const string RemoteTargets = "remote.targets";
    public const string RemoteStart = "remote.start";
    public const string RemoteStarted = "remote.started";
    public const string RemoteAck = "remote.ack";
    public const string RemoteInput = "remote.input";
    public const string RemoteStop = "remote.stop";
}

public sealed record BatteryStateBody(int Level, bool Charging);
public sealed record RingBody(bool Ring);
public sealed record LinkOpenBody(string Url, string? Text = null);

public sealed record WindowInfo(string Id, string Title, string App);
public sealed record RemoteTargetsBody(IReadOnlyList<MonitorInfo>? Monitors = null, IReadOnlyList<WindowInfo>? Windows = null);
public sealed record RemoteStartBody(string Target, int MaxWidth = 1600, int Quality = 60);
public sealed record RemoteStartedBody(string StreamId, int Width, int Height, bool Control);
public sealed record RemoteAckBody(string StreamId, long Seq);
public sealed record RemoteInputBody(string StreamId, string Kind, double X = 0, double Y = 0, int Dy = 0, string? Text = null, string? Key = null);
public sealed record RemoteStopBody(string StreamId);

/// <summary>Remote frame: [0x02][streamId 16][seq uint32 BE][JPEG].</summary>
public static class RemoteFrame
{
    public const byte Kind = 0x02;
    public const int HeaderSize = 21;

    public static byte[] Encode(string streamId, uint seq, ReadOnlySpan<byte> jpeg)
    {
        var frame = new byte[HeaderSize + jpeg.Length];
        frame[0] = Kind;
        BinaryFrame.IdToBytes(streamId).CopyTo(frame.AsSpan(1, 16));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(17, 4), seq);
        jpeg.CopyTo(frame.AsSpan(HeaderSize));
        return frame;
    }
}
