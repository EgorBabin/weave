using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Weave.Core;
using Weave.Core.Features;

namespace Weave.App.Platform;

/// <summary>
/// Windows clipboard via AddClipboardFormatListener on a message-only window.
/// Respects the formats password managers set to keep secrets out of clipboard monitors.
/// </summary>
public sealed class WpfClipboard : IClipboardPlatform, IDisposable
{
    private const int WmClipboardUpdate = 0x031D;
    private readonly HwndSource _window;
    private readonly Dispatcher _dispatcher;

    public WpfClipboard()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        _window = new HwndSource(new HwndSourceParameters("WeaveClipboard") { ParentWindow = new IntPtr(-3) /* HWND_MESSAGE */ });
        _window.AddHook(WndProc);
        AddClipboardFormatListener(_window.Handle);
    }

    public event Action<ClipContent>? Changed;

    public void Set(ClipContent content) => _dispatcher.BeginInvoke(() =>
    {
        var data = new DataObject();
        if (content.Kind == "text") data.SetText(content.Text ?? "");
        else if (content.Png is { } png) data.SetImage(DecodePng(png));
        if (content.Sensitive)
        {
            // Keep it out of Win+V history and cloud clipboard, like a password manager would.
            data.SetData("CanIncludeInClipboardHistory", new MemoryStream(BitConverter.GetBytes(0)));
            data.SetData("CanUploadToCloudClipboard", new MemoryStream(BitConverter.GetBytes(0)));
        }
        Retry(() => Clipboard.SetDataObject(data, copy: true));
    });

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmClipboardUpdate)
        {
            // Read a moment later: the source app may still be adding formats.
            _dispatcher.BeginInvoke(DispatcherPriority.Background, ReadAndRaise);
        }
        return IntPtr.Zero;
    }

    private void ReadAndRaise()
    {
        try
        {
            var data = Retry(Clipboard.GetDataObject);
            if (data is null) return;
            var sensitive = data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") || IsZeroFlag(data, "CanIncludeInClipboardHistory");
            if (data.GetDataPresent(DataFormats.UnicodeText) && data.GetData(DataFormats.UnicodeText) is string text)
            {
                Changed?.Invoke(new ClipContent("text", text, null, sensitive));
            }
            else if (data.GetDataPresent(DataFormats.Bitmap) && Clipboard.GetImage() is { } image)
            {
                Changed?.Invoke(new ClipContent("image", null, EncodePng(image), sensitive));
            }
        }
        catch (Exception e) when (e is COMException or ExternalException)
        {
            Log.Warn($"Clipboard read failed: {e.Message}");
        }
    }

    private static bool IsZeroFlag(IDataObject data, string format) =>
        data.GetDataPresent(format) && data.GetData(format) is MemoryStream ms && ms.Length >= 4 && BitConverter.ToInt32(ms.ToArray(), 0) == 0;

    private static byte[] EncodePng(BitmapSource image)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(image));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static BitmapSource DecodePng(byte[] png)
    {
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = new MemoryStream(png);
        img.EndInit();
        img.Freeze();
        return img;
    }

    /// <summary>The clipboard is a shared resource; another app may hold it open for a few ms.</summary>
    private static T Retry<T>(Func<T> action)
    {
        for (var i = 0; ; i++)
        {
            try { return action(); }
            catch (COMException) when (i < 5) { Thread.Sleep(30); }
        }
    }

    private static void Retry(Action action) => Retry(() => { action(); return 0; });

    public void Dispose()
    {
        RemoveClipboardFormatListener(_window.Handle);
        _window.Dispose();
    }

    [DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}
