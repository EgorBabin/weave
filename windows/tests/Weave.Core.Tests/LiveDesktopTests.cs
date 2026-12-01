using Weave.Core.Platform;

namespace Weave.Core.Tests;

/// <summary>Touch the real desktop; run with WEAVE_LIVE=1 (skipped in CI).</summary>
public class LiveDesktopTests
{
    private static bool Live => Environment.GetEnvironmentVariable("WEAVE_LIVE") == "1";

    [Fact]
    public void ListsWindowsAndCapturesOne()
    {
        if (!Live) return;
        var windows = Desktop.ListWindows();
        Assert.NotEmpty(windows);
        var app = Environment.GetEnvironmentVariable("WEAVE_LIVE_APP");
        var w = app is null ? windows[0] : windows.First(x => x.App.Equals(app, StringComparison.OrdinalIgnoreCase));
        var shot = Desktop.CaptureJpeg("window:" + w.Id, 1280, 60);
        Assert.NotNull(shot);
        Assert.True(shot!.Value.Jpeg.Length > 1000, $"{w.App}: {shot.Value.Jpeg.Length} bytes");
        var dir = Environment.GetEnvironmentVariable("WEAVE_LIVE_OUT");
        if (dir is not null) File.WriteAllBytes(Path.Combine(dir, "window.jpg"), shot.Value.Jpeg);
        Console.WriteLine($"{windows.Count} windows; captured '{w.App}' {shot.Value.Width}x{shot.Value.Height}, {shot.Value.Jpeg.Length / 1024} KiB");
    }

    [Fact]
    public void DetectsModernStandby()
    {
        if (!Live) return;
        Console.WriteLine($"Modern Standby: {Features.WindowsPowerPlatform.SupportsModernStandby()}");
    }
}
