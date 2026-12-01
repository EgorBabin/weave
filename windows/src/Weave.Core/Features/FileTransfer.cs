using System.Collections.Concurrent;
using System.Security.Cryptography;
using Weave.Core.Net;
using Weave.Core.Protocol;

namespace Weave.Core.Features;

public enum TransferDirection { Incoming, Outgoing }
public enum TransferState { Waiting, Running, Done, Failed, Cancelled }

/// <summary>Observable state of one transfer, for the UI.</summary>
public sealed class TransferInfo
{
    public required string Id { get; init; }
    public required TransferDirection Direction { get; init; }
    public required string DeviceName { get; init; }
    public required string Purpose { get; init; }
    public required IReadOnlyList<FileMeta> Files { get; init; }
    public long TotalBytes => Files.Sum(f => f.Size);
    public long Bytes { get; internal set; }
    public TransferState State { get; internal set; } = TransferState.Waiting;
    public string? Error { get; internal set; }
    public List<string> SavedPaths { get; } = [];
    public double Progress => TotalBytes == 0 ? (State == TransferState.Done ? 1 : 0) : (double)Bytes / TotalBytes;
}

/// <summary>Streaming file transfer over the session (PROTOCOL.md §6), both directions.</summary>
public sealed class FileTransfer
{
    private static readonly TimeSpan AcceptTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DoneTimeout = TimeSpan.FromSeconds(120);

    private readonly WeaveHost _host;
    private readonly Func<string> _saveFolder;
    private readonly ConcurrentDictionary<string, Outgoing> _out = new();
    private readonly ConcurrentDictionary<string, Incoming> _in = new();

    public FileTransfer(WeaveHost host, Func<string> saveFolder)
    {
        _host = host;
        _saveFolder = saveFolder;
        host.AddCapability(Capabilities.Files);
        host.RegisterHandler(FeatureTypes.FileOffer, OnOfferAsync);
        host.RegisterHandler(FeatureTypes.FileAccept, (_, e) => Complete(e, accepted: true));
        host.RegisterHandler(FeatureTypes.FileReject, (_, e) => Complete(e, accepted: false));
        host.RegisterHandler(FeatureTypes.FileDone, OnDoneAsync);
        host.RegisterHandler(FeatureTypes.FileEnd, OnEndAsync);
        host.RegisterHandler(FeatureTypes.FileCancel, OnCancelAsync);
        host.RegisterHandler(FeatureTypes.FileProgress, OnProgressAsync);
        host.BinaryHandler = OnBinaryAsync;
        host.SessionEnded += OnSessionEnded;
    }

    public event Action<TransferInfo>? Updated;

    // ---------------- Outgoing ----------------

    private sealed class Outgoing(TransferInfo info, PeerSession session, IReadOnlyList<string> paths)
    {
        public TransferInfo Info { get; } = info;
        public PeerSession Session { get; } = session;
        public IReadOnlyList<string> Paths { get; } = paths;
        public TaskCompletionSource<bool> Accepted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<FileDoneBody> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationTokenSource Cts { get; } = new();
    }

    /// <summary>Starts sending files; returns immediately with the transfer's live info.</summary>
    public TransferInfo Send(PeerSession session, IReadOnlyList<string> paths, string purpose = "files", string? replyTo = null,
        IReadOnlyList<string>? displayNames = null)
    {
        var files = paths.Select((p, i) => new FileMeta(displayNames?[i] ?? Path.GetFileName(p), new FileInfo(p).Length, MimeOf(p))).ToList();
        var info = new TransferInfo
        {
            Id = Guid.NewGuid().ToString(), Direction = TransferDirection.Outgoing, DeviceName = session.Device.Name,
            Purpose = purpose, Files = files,
        };
        var o = new Outgoing(info, session, paths);
        _out[info.Id] = o;
        _ = Task.Run(() => RunOutgoingAsync(o, replyTo)); // never block the session's receive loop
        Updated?.Invoke(info);
        return info;
    }

    public async Task CancelAsync(string transferId)
    {
        if (_out.TryGetValue(transferId, out var o))
        {
            o.Cts.Cancel();
            await TrySend(o.Session, FeatureTypes.FileCancel, new FileCancelBody(transferId, "cancelled"));
        }
        else if (_in.TryRemove(transferId, out var i))
        {
            i.Abort(TransferState.Cancelled, null);
            Updated?.Invoke(i.Info);
            await TrySend(i.Session, FeatureTypes.FileCancel, new FileCancelBody(transferId, "cancelled"));
        }
    }

    private async Task RunOutgoingAsync(Outgoing o, string? replyTo)
    {
        var info = o.Info;
        var ct = o.Cts.Token;
        try
        {
            await o.Session.SendAsync(FeatureTypes.FileOffer, new FileOfferBody(info.Id, info.Files, info.Purpose), replyTo, ct);
            if (!await o.Accepted.Task.WaitAsync(AcceptTimeout, ct)) throw new IOException("rejected");

            info.State = TransferState.Running;
            Updated?.Invoke(info);
            var buffer = new byte[BinaryFrame.MaxPayload];
            var lastUpdate = Environment.TickCount64;
            for (var i = 0; i < o.Paths.Count; i++)
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using var fs = new FileStream(o.Paths[i], FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, true);
                int n;
                while ((n = await fs.ReadAsync(buffer, ct)) > 0)
                {
                    hash.AppendData(buffer, 0, n);
                    await o.Session.Connection.SendBinaryAsync(BinaryFrame.Encode(info.Id, i, buffer.AsSpan(0, n)), ct);
                    if (info.Purpose != "files") info.Bytes += n; // screenshots: no receiver progress needed
                    if (Environment.TickCount64 - lastUpdate > 250) { lastUpdate = Environment.TickCount64; Updated?.Invoke(info); }
                }
                await o.Session.SendAsync(FeatureTypes.FileEnd,
                    new FileEndBody(info.Id, i, Convert.ToHexStringLower(hash.GetHashAndReset())), null, ct);
            }

            var done = await o.Done.Task.WaitAsync(DoneTimeout, ct);
            info.Bytes = info.TotalBytes;
            info.State = done.Ok ? TransferState.Done : TransferState.Failed;
            info.Error = done.Reason;
        }
        catch (OperationCanceledException)
        {
            info.State = TransferState.Cancelled;
        }
        catch (Exception e)
        {
            info.State = TransferState.Failed;
            info.Error = e is TimeoutException ? "timeout" : e.Message;
            Log.Warn($"Send {info.Id} failed: {info.Error}");
            await TrySend(o.Session, FeatureTypes.FileCancel, new FileCancelBody(info.Id, info.Error));
        }
        finally
        {
            _out.TryRemove(info.Id, out _);
            Updated?.Invoke(info);
        }
    }

    private Task Complete(Envelope e, bool accepted)
    {
        var id = e.BodyAs<FileTransferRef>().TransferId;
        if (_out.TryGetValue(id, out var o)) o.Accepted.TrySetResult(accepted);
        return Task.CompletedTask;
    }

    private Task OnDoneAsync(PeerSession s, Envelope e)
    {
        var body = e.BodyAs<FileDoneBody>();
        if (_out.TryGetValue(body.TransferId, out var o)) o.Done.TrySetResult(body);
        return Task.CompletedTask;
    }

    private Task OnProgressAsync(PeerSession s, Envelope e)
    {
        var body = e.BodyAs<FileProgressBody>();
        if (_out.TryGetValue(body.TransferId, out var o))
        {
            o.Info.Bytes = Math.Min(body.Bytes, o.Info.TotalBytes);
            Updated?.Invoke(o.Info);
        }
        return Task.CompletedTask;
    }

    // ---------------- Incoming ----------------

    private sealed class Incoming(TransferInfo info, PeerSession session, string folder)
    {
        public TransferInfo Info { get; } = info;
        public PeerSession Session { get; } = session;
        public string Folder { get; } = folder;
        public int Index { get; set; } = -1;
        public FileStream? Stream { get; set; }
        public IncrementalHash Hash { get; } = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public long FileBytes { get; set; }
        public long LastProgressTick { get; set; }
        public SemaphoreSlim Lock { get; } = new(1, 1);

        public string PartPath(int i) => Path.Combine(Folder, $".{Info.Id}.{i}.part");

        public void Abort(TransferState state, string? error)
        {
            Stream?.Dispose();
            Stream = null;
            for (var i = 0; i < Info.Files.Count; i++) TryDelete(PartPath(i));
            Info.State = state;
            Info.Error = error;
        }
    }

    private async Task OnOfferAsync(PeerSession s, Envelope e)
    {
        var offer = e.BodyAs<FileOfferBody>();
        var folder = _saveFolder();
        Directory.CreateDirectory(folder);
        var info = new TransferInfo
        {
            Id = offer.TransferId, Direction = TransferDirection.Incoming, DeviceName = s.Device.Name,
            Purpose = offer.Purpose, Files = offer.Files, State = TransferState.Running,
        };
        _in[info.Id] = new Incoming(info, s, folder);
        Updated?.Invoke(info);
        await s.SendAsync(FeatureTypes.FileAccept, new FileTransferRef(info.Id)); // paired devices are trusted
    }

    private async Task OnBinaryAsync(PeerSession s, ReadOnlyMemory<byte> frame)
    {
        if (!BinaryFrame.TryDecode(frame, out var id, out var index, out var payload)) return;
        if (!_in.TryGetValue(id, out var t) || t.Session != s) return;
        await t.Lock.WaitAsync();
        try
        {
            if (index != t.Index)
            {
                if (index != t.Index + 1 || index >= t.Info.Files.Count) { await FailIncomingAsync(t, "out_of_order"); return; }
                StartFile(t, index);
            }
            await t.Stream!.WriteAsync(payload);
            t.Hash.AppendData(payload.Span);
            t.FileBytes += payload.Length;
            t.Info.Bytes += payload.Length;
            if (t.FileBytes > t.Info.Files[index].Size) { await FailIncomingAsync(t, "too_large"); return; }

            if (Environment.TickCount64 - t.LastProgressTick > 500)
            {
                t.LastProgressTick = Environment.TickCount64;
                Updated?.Invoke(t.Info);
                await s.SendAsync(FeatureTypes.FileProgress, new FileProgressBody(id, t.Info.Bytes));
            }
        }
        finally { t.Lock.Release(); }
    }

    private static void StartFile(Incoming t, int index)
    {
        t.Stream?.Dispose();
        t.Index = index;
        t.FileBytes = 0;
        t.Hash.GetHashAndReset();
        t.Stream = new FileStream(t.PartPath(index), FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true);
    }

    private async Task OnEndAsync(PeerSession s, Envelope e)
    {
        var end = e.BodyAs<FileEndBody>();
        if (!_in.TryGetValue(end.TransferId, out var t)) return;
        await t.Lock.WaitAsync();
        try
        {
            if (end.Index != t.Index) // empty file: no chunks were sent
            {
                if (end.Index != t.Index + 1) { await FailIncomingAsync(t, "out_of_order"); return; }
                StartFile(t, end.Index);
            }
            await t.Stream!.DisposeAsync();
            t.Stream = null;
            var meta = t.Info.Files[end.Index];
            var hash = Convert.ToHexStringLower(t.Hash.GetHashAndReset());
            if (t.FileBytes != meta.Size || hash != end.Sha256) { await FailIncomingAsync(t, "corrupt"); return; }

            var final = UniquePath(t.Folder, SafeName(meta.Name));
            File.Move(t.PartPath(end.Index), final);
            t.Info.SavedPaths.Add(final);

            if (end.Index == t.Info.Files.Count - 1)
            {
                t.Info.State = TransferState.Done;
                _in.TryRemove(t.Info.Id, out _);
                Updated?.Invoke(t.Info);
                Log.Info($"Received {t.Info.Files.Count} file(s) from {s.Device.Name}");
                await s.SendAsync(FeatureTypes.FileDone, new FileDoneBody(t.Info.Id, true));
            }
        }
        finally { t.Lock.Release(); }
    }

    private Task FailIncomingAsync(Incoming t, string reason)
    {
        _in.TryRemove(t.Info.Id, out _);
        t.Abort(TransferState.Failed, reason);
        Updated?.Invoke(t.Info);
        return TrySend(t.Session, FeatureTypes.FileDone, new FileDoneBody(t.Info.Id, false, reason));
    }

    private Task OnCancelAsync(PeerSession s, Envelope e)
    {
        var id = e.BodyAs<FileCancelBody>().TransferId;
        if (_in.TryRemove(id, out var t))
        {
            t.Abort(TransferState.Cancelled, null);
            Updated?.Invoke(t.Info);
        }
        if (_out.TryGetValue(id, out var o)) o.Cts.Cancel();
        return Task.CompletedTask;
    }

    private void OnSessionEnded(PeerSession s)
    {
        foreach (var t in _in.Values.Where(t => t.Session == s).ToList())
        {
            _in.TryRemove(t.Info.Id, out _);
            t.Abort(TransferState.Failed, "disconnected");
            Updated?.Invoke(t.Info);
        }
        foreach (var o in _out.Values.Where(o => o.Session == s)) o.Cts.Cancel();
    }

    // ---------------- Helpers ----------------

    internal static string SafeName(string name)
    {
        // Last path segment only; don't use Path.GetFileName ("a:b" would lose "a:" as a drive).
        var n = name.Replace('\\', '/').Split('/').Last();
        foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
        n = n.Trim().TrimStart('.');
        return string.IsNullOrEmpty(n) ? "file" : n;
    }

    internal static string UniquePath(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 1; File.Exists(path); i++) path = Path.Combine(folder, $"{stem} ({i}){ext}");
        return path;
    }

    private static string? MimeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp",
        ".mp4" => "video/mp4", ".mov" => "video/quicktime", ".mp3" => "audio/mpeg", ".pdf" => "application/pdf",
        ".txt" => "text/plain", ".zip" => "application/zip", ".apk" => "application/vnd.android.package-archive",
        _ => null,
    };

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static async Task TrySend<T>(PeerSession s, string type, T body)
    {
        try { await s.SendAsync(type, body); }
        catch (Exception e) when (e is System.Net.WebSockets.WebSocketException or OperationCanceledException) { }
    }
}
