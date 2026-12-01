using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Weave.Core.Protocol;

namespace Weave.Core.Platform;

/// <summary>Monitor enumeration and PNG capture (GDI). Requires a per-monitor DPI aware process.</summary>
public static class Screens
{
    public static IReadOnlyList<(MonitorInfo Info, Rectangle Bounds)> List()
    {
        var result = new List<(MonitorInfo, Rectangle)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hMon, _, _, _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(hMon, ref mi))
            {
                var r = mi.rcMonitor;
                var bounds = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                var primary = (mi.dwFlags & 1) != 0;
                result.Add((new MonitorInfo(mi.szDevice, "", primary, bounds.Width, bounds.Height), bounds));
            }
            return true;
        }, IntPtr.Zero);

        // Friendly names: "Display 1", "Display 2"… with the primary first.
        return result
            .OrderByDescending(m => m.Item1.Primary).ThenBy(m => m.Item2.Left)
            .Select((m, i) => (m.Item1 with { Name = $"Display {i + 1}" }, m.Item2))
            .ToList();
    }

    /// <summary>Captures one monitor (by device id) or the whole virtual desktop ("all") as PNG.</summary>
    public static byte[] CapturePng(string monitor)
    {
        var monitors = List();
        Rectangle bounds;
        if (monitor == "all" || monitors.Count == 0)
        {
            bounds = monitors.Aggregate(Rectangle.Empty, (acc, m) => acc.IsEmpty ? m.Bounds : Rectangle.Union(acc, m.Bounds));
        }
        else
        {
            bounds = monitors.FirstOrDefault(m => m.Info.Id == monitor).Bounds;
            if (bounds.IsEmpty) bounds = monitors[0].Bounds;
        }

        using var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(bmp))
            g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);
}
