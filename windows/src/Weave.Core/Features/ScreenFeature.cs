using Weave.Core.Net;
using Weave.Core.Protocol;

namespace Weave.Core.Features;

/// <summary>PC screenshots on request from a phone (PROTOCOL.md §10).</summary>
public sealed class ScreenFeature
{
    private readonly FileTransfer _files;

    public ScreenFeature(WeaveHost host, FileTransfer files)
    {
        _files = files;
        host.AddCapability(Capabilities.Screen);
        host.RegisterHandler(FeatureTypes.ScreenMonitors, OnMonitorsAsync);
        host.RegisterHandler(FeatureTypes.ScreenCapture, OnCaptureAsync);
    }

    private static Task OnMonitorsAsync(PeerSession s, Envelope e)
    {
        var monitors = Platform.Screens.List().Select(m => m.Info).ToList();
        return s.SendAsync(FeatureTypes.ScreenMonitors, new ScreenMonitorsBody(monitors), e.Id);
    }

    private Task OnCaptureAsync(PeerSession s, Envelope e)
    {
        var monitor = e.BodyAs<ScreenCaptureBody>().Monitor;
        var png = Platform.Screens.CapturePng(monitor);
        var dir = Path.Combine(Path.GetTempPath(), "Weave");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"screenshot-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(path, png);
        var name = $"Screenshot {DateTime.Now:yyyy-MM-dd HH.mm.ss}.png";
        var info = _files.Send(s, [path], "screenshot", e.Id, [name]);
        Log.Info($"Screenshot {monitor} ({png.Length / 1024} KiB) → {s.Device.Name}");
        _ = DeleteWhenFinishedAsync(info, path);
        return Task.CompletedTask;
    }

    private static async Task DeleteWhenFinishedAsync(TransferInfo info, string path)
    {
        while (info.State is TransferState.Waiting or TransferState.Running) await Task.Delay(1000);
        try { File.Delete(path); } catch (IOException) { }
    }
}
