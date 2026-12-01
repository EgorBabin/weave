using System.Collections.Concurrent;
using System.Security.Cryptography;
using Weave.Core.Net;
using Weave.Core.Platform;
using Weave.Core.Protocol;

namespace Weave.Core.Features;

public enum RemoteAccess { Ask, View, Control, Deny }

/// <summary>
/// Remote screen (PROTOCOL.md §12): streams a monitor or a single window to a phone as JPEG frames and,
/// if the PC user allowed it for that device, injects taps, scrolls and text.
/// </summary>
public sealed class RemoteScreen
{
    private const int MaxInFlight = 2;
    private static readonly TimeSpan MinFrameInterval = TimeSpan.FromMilliseconds(70); // ≤ ~14 fps
    private static readonly TimeSpan IdleInterval = TimeSpan.FromMilliseconds(250);

    private readonly WeaveHost _host;
    private readonly Func<string, RemoteAccess> _access;
    private readonly Func<PeerSession, Task<RemoteAccess>> _ask;
    private readonly ConcurrentDictionary<string, Stream> _streams = new();

    public RemoteScreen(WeaveHost host, Func<string, RemoteAccess> access, Func<PeerSession, Task<RemoteAccess>> ask)
    {
        _host = host;
        _access = access;
        _ask = ask;
        host.AddCapability(Capabilities2.Remote);
        host.RegisterHandler(PhoneTypes.RemoteTargets, OnTargetsAsync);
        host.RegisterHandler(PhoneTypes.RemoteStart, OnStartAsync);
        host.RegisterHandler(PhoneTypes.RemoteAck, OnAckAsync);
        host.RegisterHandler(PhoneTypes.RemoteInput, OnInputAsync);
        host.RegisterHandler(PhoneTypes.RemoteStop, (_, e) => { Stop(e.BodyAs<RemoteStopBody>().StreamId); return Task.CompletedTask; });
        host.SessionEnded += s => { foreach (var st in _streams.Values.Where(x => x.Session == s)) Stop(st.Id); };
    }

    /// <summary>Raised when watching starts/stops: (device name, watching).</summary>
    public event Action<string, bool>? WatchingChanged;

    public bool IsWatched => !_streams.IsEmpty;

    public void StopAll()
    {
        foreach (var id in _streams.Keys) Stop(id);
    }

    private sealed class Stream(string id, PeerSession session, string target, int maxWidth, int quality, bool control)
    {
        public string Id { get; } = id;
        public PeerSession Session { get; } = session;
        public string Target { get; } = target;
        public int MaxWidth { get; } = maxWidth;
        public int Quality { get; } = quality;
        public bool Control { get; } = control;
        public SemaphoreSlim Credits { get; } = new(MaxInFlight, MaxInFlight);
        public CancellationTokenSource Cts { get; } = new();
        public uint Seq;
    }

    private static Task OnTargetsAsync(PeerSession s, Envelope e)
    {
        var monitors = Screens.List().Select(m => m.Info).ToList();
        return s.SendAsync(PhoneTypes.RemoteTargets, new RemoteTargetsBody(monitors, Desktop.ListWindows()), e.Id);
    }

    private async Task OnStartAsync(PeerSession s, Envelope e)
    {
        var req = e.BodyAs<RemoteStartBody>();
        var access = _access(s.Device.DeviceId);
        if (access == RemoteAccess.Ask) access = await _ask(s);
        if (access == RemoteAccess.Deny)
        {
            await s.SendAsync(MessageTypes.Error, new ErrorBody("denied", "The PC user declined remote access"), e.Id);
            return;
        }

        Desktop.Activate(req.Target);
        var first = Desktop.CaptureJpeg(req.Target, Math.Clamp(req.MaxWidth, 320, 3840), req.Quality);
        if (first is null)
        {
            await s.SendAsync(MessageTypes.Error, new ErrorBody("bad_request", "target not found"), e.Id);
            return;
        }

        var st = new Stream(Guid.NewGuid().ToString(), s, req.Target, Math.Clamp(req.MaxWidth, 320, 3840), req.Quality,
            access == RemoteAccess.Control);
        _streams[st.Id] = st;
        await s.SendAsync(PhoneTypes.RemoteStarted, new RemoteStartedBody(st.Id, first.Value.Width, first.Value.Height, st.Control), e.Id);
        Log.Info($"Remote screen → {s.Device.Name}: {req.Target} ({access})");
        WatchingChanged?.Invoke(s.Device.Name, true);
        _ = Task.Run(() => RunAsync(st));
    }

    private async Task RunAsync(Stream st)
    {
        var ct = st.Cts.Token;
        byte[]? lastHash = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var started = DateTime.UtcNow;
                // Back-pressure: wait for the phone to acknowledge earlier frames (or 2 s, then reset).
                if (!await st.Credits.WaitAsync(TimeSpan.FromSeconds(2), ct))
                {
                    while (st.Credits.CurrentCount < MaxInFlight) st.Credits.Release();
                    continue;
                }
                var frame = Desktop.CaptureJpeg(st.Target, st.MaxWidth, st.Quality);
                if (frame is null) { Stop(st.Id); break; }

                var hash = SHA256.HashData(frame.Value.Jpeg);
                if (lastHash is not null && hash.AsSpan().SequenceEqual(lastHash))
                {
                    st.Credits.Release(); // nothing changed: don't spend bandwidth
                    await Task.Delay(IdleInterval, ct);
                    continue;
                }
                lastHash = hash;
                await st.Session.Connection.SendBinaryAsync(RemoteFrame.Encode(st.Id, ++st.Seq, frame.Value.Jpeg), ct);

                var wait = MinFrameInterval - (DateTime.UtcNow - started);
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Warn($"Remote stream {st.Id} ended: {ex.Message}");
            Stop(st.Id);
        }
    }

    private Task OnAckAsync(PeerSession s, Envelope e)
    {
        if (_streams.TryGetValue(e.BodyAs<RemoteAckBody>().StreamId, out var st) && st.Credits.CurrentCount < MaxInFlight)
            st.Credits.Release();
        return Task.CompletedTask;
    }

    private Task OnInputAsync(PeerSession s, Envelope e)
    {
        var input = e.BodyAs<RemoteInputBody>();
        if (!_streams.TryGetValue(input.StreamId, out var st) || st.Session != s || !st.Control) return Task.CompletedTask;
        var bounds = Desktop.TargetBounds(st.Target);
        if (bounds.IsEmpty) return Task.CompletedTask;
        if (input.Kind is "tap" or "rightTap") Desktop.Activate(st.Target);
        switch (input.Kind)
        {
            case "tap": Desktop.Click(bounds, input.X, input.Y, right: false); break;
            case "rightTap": Desktop.Click(bounds, input.X, input.Y, right: true); break;
            case "scroll": Desktop.Scroll(bounds, input.X, input.Y, Math.Clamp(input.Dy, -20, 20)); break;
            case "text" when input.Text is { Length: > 0 and < 4096 } t: Desktop.Text(t); break;
            case "key" when input.Key is { } k: Desktop.Key(k); break;
        }
        return Task.CompletedTask;
    }

    private void Stop(string id)
    {
        if (!_streams.TryRemove(id, out var st)) return;
        st.Cts.Cancel();
        _ = st.Session.SendAsync(PhoneTypes.RemoteStop, new RemoteStopBody(id)).ContinueWith(_ => { });
        Log.Info($"Remote screen stopped ({st.Session.Device.Name})");
        WatchingChanged?.Invoke(st.Session.Device.Name, !_streams.IsEmpty);
    }
}
