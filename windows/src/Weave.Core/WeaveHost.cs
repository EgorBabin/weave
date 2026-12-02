using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Logging;
using Weave.Core.Discovery;
using Weave.Core.Net;
using Weave.Core.Pairing;
using Weave.Core.Protocol;
using Weave.Core.Security;
using Weave.Core.Storage;

namespace Weave.Core;

/// <summary>
/// The PC side of Weave: TLS WebSocket server, pairing, sessions and message dispatch.
/// Features plug in through <see cref="RegisterHandler"/> and <see cref="AddCapability"/>.
/// </summary>
public sealed class WeaveHost : IAsyncDisposable
{
    public const string Path = "/weave/v1";
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(30);
    private const int MaxBadProofs = 5;
    public static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan KeepAliveTimeout = TimeSpan.FromSeconds(7);

    private readonly string _dataDir;
    private readonly ConcurrentDictionary<string, PeerSession> _sessions = new();
    private readonly ConcurrentDictionary<string, Func<PeerSession, Envelope, Task>> _handlers = new();
    private readonly HashSet<string> _capabilities = [];
    private readonly X509Certificate2 _certificate;
    private WebApplication? _web;
    private MdnsAdvertiser? _mdns;
    private BluetoothServer? _bluetooth;
    private PairingSession? _pairing;
    private int _badProofs;

    public WeaveHost(string dataDir, string appVersion)
    {
        _dataDir = dataDir;
        AppVersion = appVersion;
        var settingsPath = System.IO.Path.Combine(dataDir, "settings.json");
        Settings = JsonFile.Read<HostSettings>(settingsPath) ?? new HostSettings();
        JsonFile.Write(settingsPath, Settings);
        Devices = new PairedDeviceStore(System.IO.Path.Combine(dataDir, "devices.json"));
        _certificate = IdentityStore.LoadOrCreate(System.IO.Path.Combine(dataDir, "identity.bin"), "Weave Host");
        Fingerprint = Security.Fingerprint.Of(_certificate);
        RegisterHandler(MessageTypes.Unpair, OnUnpairRequestAsync);
    }

    public string AppVersion { get; }
    public HostSettings Settings { get; }
    public string Fingerprint { get; }
    internal X509Certificate2 Certificate => _certificate;
    public PairedDeviceStore Devices { get; }
    public IReadOnlyCollection<PeerSession> Sessions => _sessions.Values.ToList();
    public PairingSession? ActivePairing => _pairing is { IsActive: true } p ? p : null;

    public event Action? SessionsChanged;
    public event Action<PairedDevice>? Paired;
    public event Action<PeerSession>? SessionStarted;

    public void AddCapability(string capability)
    {
        lock (_capabilities) _capabilities.Add(capability);
    }

    public void RegisterHandler(string type, Func<PeerSession, Envelope, Task> handler) => _handlers[type] = handler;

    /// <summary>Receives binary frames (file chunks, PROTOCOL.md §6).</summary>
    public Func<PeerSession, ReadOnlyMemory<byte>, Task>? BinaryHandler { get; set; }

    public event Action<PeerSession>? SessionEnded;

    public bool IsConnected(string deviceId) => _sessions.ContainsKey(deviceId);

    public async Task BroadcastAsync<T>(string type, T body, string? capability = null)
    {
        foreach (var s in _sessions.Values)
        {
            if (capability is not null && !s.Supports(capability)) continue;
            try { await s.SendAsync(type, body); }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException) { }
        }
    }

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new ForwardingLoggerProvider());
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.ListenAnyIP(Settings.Port, listen => listen.UseHttps(https =>
            {
                https.ServerCertificate = _certificate;
                https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
                https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
                // Self-signed peers: trust is decided by pinning in HandleConnectionAsync.
                https.ClientCertificateValidation = (_, _, _) => true;
            }));
        });

        var app = builder.Build();
        // A phone that loses Wi-Fi or powers off sends no FIN, so liveness comes from pings:
        // ping every 5 s, give up after 7 s without a pong => offline shown within ~12 s.
        app.UseWebSockets(new WebSocketOptions
        {
            KeepAliveInterval = KeepAliveInterval,
            KeepAliveTimeout = KeepAliveTimeout,
        });
        app.Map(Path, async ctx =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            var cert = ctx.Connection.ClientCertificate ?? await ctx.Connection.GetClientCertificateAsync();
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            var remote = $"{ctx.Connection.RemoteIpAddress}:{ctx.Connection.RemotePort}";
            await HandleConnectionAsync(ws, cert, remote, ctx.RequestAborted);
        });

        await app.StartAsync();
        _web = app;
        Log.Info($"Listening on :{Settings.Port}, fingerprint {Fingerprint}");

        _mdns = new MdnsAdvertiser(Settings.Name, Settings.DeviceId, Settings.Port,
            new Dictionary<string, string>
            {
                ["v"] = ProtocolJson.Version.ToString(),
                ["id"] = Settings.DeviceId,
                ["fp"] = Fingerprint[..16],
            },
            NetworkInfo.GetReachableAddresses);
        _mdns.Start();

        _bluetooth = new BluetoothServer(_certificate, RunChannelAsync);
        _bluetooth.Start();
    }

    /// <summary>True when the Bluetooth fallback channel is listening.</summary>
    public bool BluetoothAvailable => _bluetooth?.IsRunning == true;

    public PairingUri StartPairing()
    {
        _pairing = new PairingSession();
        Interlocked.Exchange(ref _badProofs, 0);
        return new PairingUri(ProtocolJson.Version, Settings.DeviceId, Settings.Name,
            NetworkInfo.GetReachableAddresses(), Settings.Port, Fingerprint, _pairing.SecretHex);
    }

    public void CancelPairing() => _pairing = null;

    public async Task UnpairAsync(string deviceId)
    {
        if (_sessions.TryGetValue(deviceId, out var s))
        {
            try { await s.SendAsync(MessageTypes.Unpair, new EmptyBody()); } catch { /* best effort */ }
            await s.Connection.CloseAsync(CloseCodes.Unpaired, "unpaired");
        }
        Devices.Remove(deviceId);
    }

    internal async Task HandleConnectionAsync(WebSocket ws, X509Certificate2? cert, string remote, CancellationToken ct)
    {
        var conn = new PeerConnection(ws, remote);
        if (cert is null)
        {
            await conn.CloseAsync(CloseCodes.NotPaired, "client certificate required");
            return;
        }
        await RunChannelAsync(conn, Security.Fingerprint.Of(cert), ct);
    }

    /// <summary>
    /// Runs one authenticated channel (any transport): pairing if the fingerprint is unknown, then hello and
    /// the session loop. <paramref name="peerFp"/> must come from the transport's authentication, never from a message.
    /// </summary>
    internal async Task RunChannelAsync(IPeerChannel conn, string peerFp, CancellationToken ct)
    {
        var remote = conn.Remote;
        PeerSession? session = null;
        try
        {
            using var hs = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hs.CancelAfter(HandshakeTimeout);

            var device = Devices.FindByFingerprint(peerFp) ?? await TryPairAsync(conn, peerFp, hs.Token);
            if (device is null) return;

            var first = await conn.ReceiveAsync(hs.Token);
            if (first is null) return;
            if (first.V != ProtocolJson.Version)
            {
                await conn.CloseAsync(CloseCodes.UnsupportedVersion, $"protocol {first.V} not supported");
                return;
            }
            if (first.Type != MessageTypes.Hello)
            {
                await conn.CloseAsync(CloseCodes.NotPaired, "expected hello");
                return;
            }

            var hello = first.BodyAs<HelloBody>();
            if (hello.Name != device.Name)
            {
                device = device with { Name = hello.Name };
                Devices.Upsert(device);
            }
            await conn.SendAsync(MessageTypes.Hello, MyHello(), first.Id, ct);

            session = new PeerSession(device, conn, hello);
            if (_sessions.TryGetValue(device.DeviceId, out var old))
                _ = old.Connection.CloseAsync(CloseCodes.Replaced, "replaced");
            _sessions[device.DeviceId] = session;
            Devices.Touch(device.DeviceId, DateTimeOffset.UtcNow);
            Log.Info($"Session started: {device.Name} ({conn.Transport} {remote})");
            SessionsChanged?.Invoke();
            try { SessionStarted?.Invoke(session); }
            catch (Exception e) { Log.Error("SessionStarted handler failed", e); }

            while (await conn.ReceiveMessageAsync(ct) is { } msg)
            {
                if (msg.Envelope is { } env) await DispatchAsync(session, env);
                else if (BinaryHandler is { } bh) await bh(session, msg.Binary);
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException e) { Log.Info($"Connection {remote} dropped: {e.Message}"); }
        catch (ProtocolException e)
        {
            Log.Warn($"Protocol error from {remote}: {e.Message}");
            await conn.CloseAsync((int)WebSocketCloseStatus.ProtocolError, e.Message);
        }
        catch (Exception e) { Log.Error($"Session {remote} failed", e); }
        finally
        {
            if (session is not null && _sessions.TryGetValue(session.Device.DeviceId, out var cur) && cur == session)
            {
                _sessions.TryRemove(session.Device.DeviceId, out _);
                Devices.Touch(session.Device.DeviceId, DateTimeOffset.UtcNow);
                Log.Info($"Session ended: {session.Device.Name}");
                SessionsChanged?.Invoke();
                SessionEnded?.Invoke(session);
            }
        }
    }

    private async Task<PairedDevice?> TryPairAsync(IPeerChannel conn, string peerFp, CancellationToken ct)
    {
        var env = await conn.ReceiveAsync(ct);
        if (env?.Type != MessageTypes.PairRequest)
        {
            await conn.CloseAsync(CloseCodes.NotPaired, "not paired");
            return null;
        }

        var pairing = _pairing;
        string? reject = pairing is null ? "no_session" : pairing.IsActive ? null : "expired";
        var req = env.BodyAs<PairRequestBody>();

        if (reject is null && !PairingCrypto.Verify(PairingCrypto.ClientProof(pairing!.Secret, peerFp, Fingerprint), req.Proof))
        {
            reject = "bad_proof";
            if (Interlocked.Increment(ref _badProofs) >= MaxBadProofs) _pairing = null; // brute-force guard
        }
        if (reject is null && !pairing!.TryConsume()) reject = "expired";

        if (reject is not null)
        {
            Log.Warn($"Pairing rejected from {conn.Remote}: {reject}");
            await conn.SendAsync(MessageTypes.PairReject, new PairRejectBody(reject), env.Id, ct);
            await conn.CloseAsync(CloseCodes.NotPaired, reject);
            return null;
        }

        var device = new PairedDevice(req.DeviceId, req.Name, req.Model, req.Platform, peerFp, DateTimeOffset.UtcNow);
        Devices.Upsert(device);
        _pairing = null;
        await conn.SendAsync(MessageTypes.PairAccept,
            new PairAcceptBody(Settings.DeviceId, Settings.Name, "windows", AppVersion,
                PairingCrypto.HostProof(pairing!.Secret, Fingerprint, peerFp)),
            env.Id, ct);
        Log.Info($"Paired with {device.Name} ({device.Model})");
        Paired?.Invoke(device);
        return device;
    }

    private HelloBody MyHello()
    {
        string[] caps;
        lock (_capabilities) caps = [.. _capabilities];
        return new HelloBody(Settings.DeviceId, Settings.Name, "windows", AppVersion, ProtocolJson.Version, caps);
    }

    private async Task DispatchAsync(PeerSession session, Envelope env)
    {
        if (!_handlers.TryGetValue(env.Type, out var handler)) return; // unknown types are ignored (§3)
        try
        {
            await handler(session, env);
        }
        catch (Exception e)
        {
            Log.Error($"Handler '{env.Type}' failed", e);
            await session.SendAsync(MessageTypes.Error, new ErrorBody("internal", e.Message), env.Id);
        }
    }

    private async Task OnUnpairRequestAsync(PeerSession s, Envelope _)
    {
        Log.Info($"{s.Device.Name} unpaired itself");
        Devices.Remove(s.Device.DeviceId);
        await s.Connection.CloseAsync(CloseCodes.Unpaired, "unpaired");
    }

    public async ValueTask DisposeAsync()
    {
        _mdns?.Dispose();
        _bluetooth?.Dispose();
        await Task.WhenAll(_sessions.Values.Select(s => s.Connection.CloseAsync(1001, "host shutting down")));
        if (_web is not null)
        {
            // Don't wait for Kestrel's default 30 s graceful drain of open WebSockets.
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try { await _web.StopAsync(cts.Token); } catch (OperationCanceledException) { }
            await _web.DisposeAsync();
        }
        _certificate.Dispose();
    }

    private sealed class ForwardingLoggerProvider : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new ForwardingLogger(categoryName);
        public void Dispose() { }

        private sealed class ForwardingLogger(string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                var msg = $"[{category}] {formatter(state, exception)}";
                if (logLevel >= LogLevel.Error) Core.Log.Error(msg, exception);
                else Core.Log.Warn(msg);
            }
        }
    }
}
