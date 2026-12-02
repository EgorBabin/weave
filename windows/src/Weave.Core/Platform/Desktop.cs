using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using Weave.Core.Protocol;

namespace Weave.Core.Platform;

/// <summary>Window listing, capture and input injection for the remote screen (process is per-monitor DPI aware).</summary>
public static class Desktop
{
    public static IReadOnlyList<WindowInfo> ListWindows()
    {
        var result = new List<WindowInfo>();
        var self = Environment.ProcessId;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindow(hwnd, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
            if (DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out int cloaked, 4) == 0 && cloaked != 0) return true;
            var len = GetWindowTextLength(hwnd);
            if (len == 0) return true;
            var sb = new StringBuilder(len + 1);
            GetWindowText(hwnd, sb, sb.Capacity);
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == self) return true;
            string app;
            try { app = Process.GetProcessById((int)pid).ProcessName; } catch (ArgumentException) { return true; }
            if (app is "TextInputHost" or "ShellExperienceHost" or "SearchHost" or "StartMenuExperienceHost") return true;
            result.Add(new WindowInfo(hwnd.ToInt64().ToString(), sb.ToString(), app));
            return true;
        }, IntPtr.Zero);
        return result;
    }

    /// <summary>Screen rectangle of a target ("monitor:&lt;id&gt;" or "window:&lt;hwnd&gt;"), or empty if gone.</summary>
    public static Rectangle TargetBounds(string target)
    {
        if (target.StartsWith("window:", StringComparison.Ordinal))
        {
            var hwnd = new IntPtr(long.Parse(target[7..]));
            if (!IsWindow(hwnd)) return Rectangle.Empty;
            // Extended frame bounds exclude the invisible resize borders.
            if (DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out RECT r, Marshal.SizeOf<RECT>()) != 0)
                GetWindowRect(hwnd, out r);
            return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        }
        var monitors = Screens.List();
        if (target == "all") // the whole virtual desktop
            return monitors.Aggregate(Rectangle.Empty, (acc, m) => acc.IsEmpty ? m.Bounds : Rectangle.Union(acc, m.Bounds));
        var id = target.StartsWith("monitor:", StringComparison.Ordinal) ? target[8..] : target;
        return monitors.FirstOrDefault(m => m.Info.Id == id).Bounds is { IsEmpty: false } b ? b : monitors.FirstOrDefault().Bounds;
    }

    /// <summary>Brings a window to front (restoring it if minimized) so it can be captured and clicked.</summary>
    public static void Activate(string target)
    {
        if (!target.StartsWith("window:", StringComparison.Ordinal)) return;
        var hwnd = new IntPtr(long.Parse(target[7..]));
        if (IsIconic(hwnd)) ShowWindow(hwnd, 9 /* SW_RESTORE */);
        // Windows only lets the foreground process change focus; a synthetic Alt press lifts that lock.
        keybd_event(0x12, 0, 0, UIntPtr.Zero);
        SetForegroundWindow(hwnd);
        keybd_event(0x12, 0, 2, UIntPtr.Zero);
    }

    /// <summary>Captures the target and encodes it as JPEG, scaled to at most <paramref name="maxWidth"/>.</summary>
    public static (byte[] Jpeg, int Width, int Height)? CaptureJpeg(string target, int maxWidth, int quality)
    {
        var bounds = TargetBounds(target);
        if (bounds.Width <= 0 || bounds.Height <= 0) return null;

        using var full = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(full))
        {
            var ok = false;
            if (target.StartsWith("window:", StringComparison.Ordinal))
            {
                var hdc = g.GetHdc();
                // PW_RENDERFULLCONTENT also renders DirectComposition/Chromium windows, even when covered.
                ok = PrintWindow(new IntPtr(long.Parse(target[7..])), hdc, 2);
                g.ReleaseHdc(hdc);
            }
            if (!ok) g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
        }

        var scale = Math.Min(1.0, (double)maxWidth / bounds.Width);
        var w = Math.Max(1, (int)(bounds.Width * scale));
        var h = Math.Max(1, (int)(bounds.Height * scale));
        using var scaled = scale < 1 ? new Bitmap(w, h, PixelFormat.Format24bppRgb) : null;
        if (scaled is not null)
        {
            using var g = Graphics.FromImage(scaled);
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.DrawImage(full, 0, 0, w, h);
        }

        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var p = new EncoderParameters(1);
        p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)Math.Clamp(quality, 20, 95));
        using var ms = new MemoryStream();
        (scaled ?? full).Save(ms, codec, p);
        return (ms.ToArray(), w, h);
    }

    // ---------------- Input ----------------

    public static void Click(Rectangle bounds, double x, double y, bool right)
    {
        MoveTo(bounds, x, y);
        var (down, up) = right ? (0x0008u, 0x0010u) : (0x0002u, 0x0004u);
        Send(Mouse(down), Mouse(up));
    }

    public static void Scroll(Rectangle bounds, double x, double y, int notches)
    {
        MoveTo(bounds, x, y);
        Send(Mouse(0x0800 /* WHEEL */, data: notches * 120));
    }

    public static void Text(string text)
    {
        var inputs = new List<INPUT>();
        foreach (var ch in text)
        {
            inputs.Add(Key(0, ch, 0x0004 /* UNICODE */));
            inputs.Add(Key(0, ch, 0x0004 | 0x0002 /* KEYUP */));
        }
        Send([.. inputs]);
    }

    public static void Key(string key)
    {
        ushort vk = key switch { "enter" => 0x0D, "backspace" => 0x08, "escape" => 0x1B, "tab" => 0x09, _ => 0 };
        if (vk != 0) Send(Key(vk, '\0', 0), Key(vk, '\0', 0x0002));
    }

    private static void MoveTo(Rectangle bounds, double x, double y)
    {
        var px = bounds.Left + Math.Clamp(x, 0, 1) * (bounds.Width - 1);
        var py = bounds.Top + Math.Clamp(y, 0, 1) * (bounds.Height - 1);
        // Absolute coordinates are 0..65535 across the whole virtual desktop.
        int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
        var nx = (int)Math.Round((px - vx) * 65535.0 / (vw - 1));
        var ny = (int)Math.Round((py - vy) * 65535.0 / (vh - 1));
        Send(Mouse(0x0001 | 0x8000 | 0x4000 /* MOVE|ABSOLUTE|VIRTUALDESK */, nx, ny));
    }

    private static INPUT Mouse(uint flags, int x = 0, int y = 0, int data = 0) =>
        new() { type = 0, u = new InputUnion { mi = new MOUSEINPUT { dx = x, dy = y, mouseData = data, dwFlags = flags } } };

    private static INPUT Key(ushort vk, char scan, uint flags) =>
        new() { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags } } };

    private static void Send(params INPUT[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());

    // ---------------- Interop ----------------

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion u; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public int mouseData; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk; public char wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; public uint pad1, pad2; }

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT value, int size);
}
