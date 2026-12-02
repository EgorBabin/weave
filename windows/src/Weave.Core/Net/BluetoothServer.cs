using System.Security.Cryptography.X509Certificates;
using InTheHand.Net.Bluetooth;
using InTheHand.Net.Sockets;

namespace Weave.Core.Net;

/// <summary>
/// Bluetooth RFCOMM listener (PROTOCOL.md §13): the fallback transport when the phone can't reach the PC over IP
/// (different network, or Android's "Block connections without VPN"). Advertises the Weave service UUID via SDP.
/// </summary>
public sealed class BluetoothServer : IDisposable
{
    public static readonly Guid ServiceUuid = new("6a1e7c2e-5f0b-4c4e-9f3a-77eaafe5a1b0");

    private readonly X509Certificate2 _certificate;
    private readonly Func<IPeerChannel, string, CancellationToken, Task> _run;
    private readonly CancellationTokenSource _cts = new();
    private BluetoothListener? _listener;

    public BluetoothServer(X509Certificate2 certificate, Func<IPeerChannel, string, CancellationToken, Task> run)
    {
        _certificate = certificate;
        _run = run;
    }

    public bool IsRunning { get; private set; }

    /// <summary>Starts listening if this PC has a Bluetooth radio. Returns false (and logs) otherwise.</summary>
    public bool Start()
    {
        try
        {
            if (BluetoothRadio.Default is null)
            {
                Log.Info("Bluetooth: no radio, fallback channel disabled");
                return false;
            }
            _listener = new BluetoothListener(ServiceUuid) { ServiceName = "Weave" };
            _listener.Start();
            IsRunning = true;
            new Thread(AcceptLoop) { IsBackground = true, Name = "Weave Bluetooth accept" }.Start();
            Log.Info($"Bluetooth: listening on RFCOMM service {ServiceUuid}");
            return true;
        }
        catch (Exception e)
        {
            Log.Warn($"Bluetooth: cannot listen ({e.Message}); fallback channel disabled");
            return false;
        }
    }

    private void AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            BluetoothClient client;
            try { client = _listener!.AcceptBluetoothClient(); }
            catch (Exception e)
            {
                if (_cts.IsCancellationRequested) return;
                Log.Warn($"Bluetooth accept failed: {e.Message}");
                Thread.Sleep(1000);
                continue;
            }
            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(BluetoothClient client)
    {
        var remote = SafeName(client);
        var stream = client.GetStream();
        string peerFp;
        try
        {
            using var hs = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            hs.CancelAfter(TimeSpan.FromSeconds(15));
            peerFp = await BluetoothAuth.AuthenticateClientAsync(stream, _certificate, hs.Token);
        }
        catch (Exception e)
        {
            Log.Warn($"Bluetooth auth with {remote} failed: {e.Message}");
            client.Dispose();
            return;
        }

        using var channel = new BluetoothChannel(stream, remote);
        try
        {
            await _run(channel, peerFp, _cts.Token);
        }
        finally
        {
            client.Dispose();
        }
    }

    private static string SafeName(BluetoothClient c)
    {
        try { return c.RemoteMachineName ?? "bluetooth"; } catch { return "bluetooth"; }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener?.Stop(); } catch { /* already stopped */ }
        IsRunning = false;
    }
}
