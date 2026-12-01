namespace Weave.Core.Protocol;

public static class Capabilities
{
    public const string Clipboard = "clipboard";
    public const string Focus = "focus";
    public const string Power = "power";
    public const string Files = "files";
    public const string Screen = "screen";
}

public static class FeatureTypes
{
    public const string ClipboardSet = "clipboard.set";
    public const string FocusState = "focus.state";
    public const string PowerAction = "power.action";
    public const string PowerTimerSet = "power.timer.set";
    public const string PowerTimerCancel = "power.timer.cancel";
    public const string PowerTimerState = "power.timer.state";
    public const string ScreenMonitors = "screen.monitors";
    public const string ScreenCapture = "screen.capture";
    public const string FileOffer = "file.offer";
    public const string FileAccept = "file.accept";
    public const string FileReject = "file.reject";
    public const string FileEnd = "file.end";
    public const string FileDone = "file.done";
    public const string FileCancel = "file.cancel";
    public const string FileProgress = "file.progress";
}

// §7 clipboard
public sealed record ClipboardSetBody(string Kind, string? Text, string? Mime, string? Data, string Hash, bool Sensitive = false);

// §8 focus
public sealed record FocusStateBody(bool? Dnd, bool? Silent);

// §9 power
public sealed record PowerActionBody(string Action);
public sealed record PowerTimerSetBody(string Action, long At);
public sealed record PowerTimerStateBody(string? Action = null, long? At = null);

// §10 screen
public sealed record MonitorInfo(string Id, string Name, bool Primary, int Width, int Height);
public sealed record ScreenMonitorsBody(IReadOnlyList<MonitorInfo>? Monitors = null);
public sealed record ScreenCaptureBody(string Monitor);

// §6 files
public sealed record FileMeta(string Name, long Size, string? Mime);
public sealed record FileOfferBody(string TransferId, IReadOnlyList<FileMeta> Files, string Purpose = "files");
public sealed record FileTransferRef(string TransferId);
public sealed record FileRejectBody(string TransferId, string? Reason = null);
public sealed record FileEndBody(string TransferId, int Index, string Sha256);
public sealed record FileDoneBody(string TransferId, bool Ok, string? Reason = null);
public sealed record FileCancelBody(string TransferId, string? Reason = null);
public sealed record FileProgressBody(string TransferId, long Bytes);

/// <summary>Binary frame codec (PROTOCOL.md §6).</summary>
public static class BinaryFrame
{
    public const byte KindFileChunk = 0x01;
    public const int HeaderSize = 21;
    public const int MaxPayload = 256 * 1024;

    public static byte[] Encode(string transferId, int index, ReadOnlySpan<byte> payload)
    {
        var frame = new byte[HeaderSize + payload.Length];
        frame[0] = KindFileChunk;
        IdToBytes(transferId).CopyTo(frame.AsSpan(1, 16));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(17, 4), (uint)index);
        payload.CopyTo(frame.AsSpan(HeaderSize));
        return frame;
    }

    public static bool TryDecode(ReadOnlyMemory<byte> frame, out string transferId, out int index, out ReadOnlyMemory<byte> payload)
    {
        transferId = "";
        index = 0;
        payload = default;
        var span = frame.Span;
        if (span.Length < HeaderSize || span[0] != KindFileChunk) return false;
        transferId = BytesToId(span.Slice(1, 16));
        index = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(span.Slice(17, 4));
        payload = frame[HeaderSize..];
        return true;
    }

    /// <summary>UUID → 16 bytes in textual order (not .NET's mixed-endian Guid layout).</summary>
    public static byte[] IdToBytes(string id) => Convert.FromHexString(Guid.Parse(id).ToString("N"));

    public static string BytesToId(ReadOnlySpan<byte> bytes) => Guid.ParseExact(Convert.ToHexStringLower(bytes), "N").ToString();
}
