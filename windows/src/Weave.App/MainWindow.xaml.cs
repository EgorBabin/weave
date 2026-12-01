using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using QRCoder;
using Weave.Core;
using Weave.Core.Features;
using Weave.Core.Security;
using Weave.Core.Storage;

namespace Weave.App;

public partial class MainWindow : Window
{
    private readonly App _app;
    private WeaveHost Host => _app.Host;
    private readonly ObservableCollection<DeviceRow> _rows = [];
    private readonly ObservableCollection<TransferRow> _transfers = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _loadingSettings;

    public MainWindow(App app)
    {
        _app = app;
        InitializeComponent();
        DeviceList.ItemsSource = _rows;
        TransferList.ItemsSource = _transfers;
        FooterText.Text = Loc.Format("Footer_Info", App.Version, Host.Settings.Port, Fingerprint.Pretty(Host.Fingerprint));
        _timer.Tick += (_, _) => { UpdateExpiry(); UpdateTimerText(); };
        _timer.Start();
        Host.Paired += d => Dispatcher.BeginInvoke(() => OnPaired(d));
        LoadSettings();
        Refresh();
        OnTimerChanged(app.Power.Timer);
    }

    public void Refresh()
    {
        var online = Host.Sessions.Select(s => s.Device.DeviceId).ToHashSet();
        _rows.Clear();
        foreach (var d in Host.Devices.All.OrderBy(d => d.Name))
            _rows.Add(new DeviceRow(d, online.Contains(d.DeviceId)));

        EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DropHint.Visibility = online.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = online.Count > 0
            ? Loc.Format("Status_Connected", string.Join(", ", _rows.Where(r => r.IsOnline).Select(r => r.Name)))
            : Loc.Get(_rows.Count == 0 ? "Status_NoDevices" : "Status_Waiting");
    }

    // ---------- Pairing ----------

    public void StartPairing()
    {
        var uri = Host.StartPairing();
        NoNetworkText.Visibility = uri.Hosts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        QrImage.Source = RenderQr(uri.ToString());
        PairPanel.Visibility = Visibility.Visible;
        PairButton.Visibility = Visibility.Collapsed;
        UpdateExpiry();
    }

    private void StopPairing()
    {
        Host.CancelPairing();
        PairPanel.Visibility = Visibility.Collapsed;
        PairButton.Visibility = Visibility.Visible;
        QrImage.Source = null;
    }

    private void UpdateExpiry()
    {
        if (PairPanel.Visibility != Visibility.Visible) return;
        var p = Host.ActivePairing;
        if (p is null)
        {
            ExpiryText.Text = Loc.Get("Pair_Expired");
            QrImage.Opacity = 0.15;
            return;
        }
        QrImage.Opacity = 1;
        var left = p.ExpiresAt - DateTimeOffset.UtcNow;
        ExpiryText.Text = Loc.Format("Pair_Expires", left < TimeSpan.Zero ? TimeSpan.Zero : left);
    }

    private void OnPaired(PairedDevice device)
    {
        StopPairing();
        Refresh();
        _app.Notify(Loc.Format("Pair_Success", device.Name));
    }

    private static BitmapImage RenderQr(string text)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(8);
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = new MemoryStream(png);
        img.EndInit();
        img.Freeze();
        return img;
    }

    private void OnPair(object sender, RoutedEventArgs e) => StartPairing();
    private void OnNewCode(object sender, RoutedEventArgs e) => StartPairing();
    private void OnCancelPairing(object sender, RoutedEventArgs e) => StopPairing();

    private async void OnUnpair(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not DeviceRow row) return;
        if (MessageBox.Show(this, Loc.Format("Confirm_Unpair", row.Name), "Weave",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        await Host.UnpairAsync(row.Id);
        Refresh();
    }

    // ---------- Timer ----------

    public void OnTimerChanged(PowerTimer? timer)
    {
        TimerPanel.Visibility = timer is null ? Visibility.Collapsed : Visibility.Visible;
        if (timer is null) return;
        TimerTitle.Text = Loc.Format("Timer_Title", Loc.Get("Timer_Action_" + timer.Action), timer.At.ToLocalTime());
        UpdateTimerText();
    }

    private void UpdateTimerText()
    {
        if (_app.Power.Timer is not { } t) return;
        var left = t.At - DateTimeOffset.UtcNow;
        TimerLeft.Text = Loc.Format("Timer_Left", left < TimeSpan.Zero ? TimeSpan.Zero : left);
    }

    private void OnCancelTimer(object sender, RoutedEventArgs e) => _app.Power.Cancel();

    // ---------- Files ----------

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var ok = e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        DropOverlay.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e) => DropOverlay.Visibility = Visibility.Collapsed;

    private void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        var files = paths.Where(File.Exists).ToList(); // folders are not supported yet
        if (files.Count > 0) _app.SendFiles(files);
    }

    public void OnTransferUpdated(TransferInfo t)
    {
        if (t.Purpose != "files") return;
        var row = _transfers.FirstOrDefault(r => r.Info.Id == t.Id);
        if (row is null)
        {
            row = new TransferRow(t);
            _transfers.Insert(0, row);
            while (_transfers.Count > 5) _transfers.RemoveAt(_transfers.Count - 1);
        }
        row.Refresh();
        TransfersPanel.Visibility = Visibility.Visible;
    }

    private async void OnCancelTransfer(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is TransferRow row) await _app.Files.CancelAsync(row.Info.Id);
    }

    // ---------- Settings ----------

    private void LoadSettings()
    {
        _loadingSettings = true;
        var s = _app.Settings;
        ClipboardCheck.IsChecked = s.ClipboardSync;
        DndFromPhone.IsChecked = s.Focus.DndFromPhone;
        DndToPhone.IsChecked = s.Focus.DndToPhone;
        SilentFromPhone.IsChecked = s.Focus.SilentFromPhone;
        SilentToPhone.IsChecked = s.Focus.SilentToPhone;
        SaveFolderText.Text = s.SaveFolder;
        _loadingSettings = false;
    }

    private void OnSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _app.UpdateSettings(_app.Settings with
        {
            ClipboardSync = ClipboardCheck.IsChecked == true,
            Focus = new FocusSettings
            {
                DndFromPhone = DndFromPhone.IsChecked == true,
                DndToPhone = DndToPhone.IsChecked == true,
                SilentFromPhone = SilentFromPhone.IsChecked == true,
                SilentToPhone = SilentToPhone.IsChecked == true,
            },
        });
    }

    private void OnChangeFolder(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { InitialDirectory = _app.Settings.SaveFolder };
        if (dlg.ShowDialog(this) != true) return;
        _app.UpdateSettings(_app.Settings with { SaveFolder = dlg.FolderName });
        SaveFolderText.Text = dlg.FolderName;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Closing the window keeps Weave running in the tray.
        e.Cancel = true;
        StopPairing();
        Hide();
    }
}

public sealed class DeviceRow(PairedDevice device, bool isOnline)
{
    public string Id { get; } = device.DeviceId;
    public string Name { get; } = device.Name;
    public bool IsOnline { get; } = isOnline;

    public string Subtitle { get; } = string.Join(" · ", new[]
    {
        device.Model,
        isOnline ? Loc.Get("Main_Online")
            : device.LastSeen is { } seen ? Loc.Format("Main_LastSeen", seen.ToLocalTime())
            : Loc.Get("Main_NeverSeen"),
    }.Where(s => !string.IsNullOrEmpty(s)));
}

public sealed class TransferRow(TransferInfo info) : INotifyPropertyChanged
{
    public TransferInfo Info { get; } = info;
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title => (Info.Direction == TransferDirection.Outgoing ? "↑ " : "↓ ") +
        (Info.Files.Count == 1 ? Info.Files[0].Name : Loc.Format("Transfer_Files", Info.Files.Count));

    public double Percent => Info.Progress * 100;
    private bool Active => Info.State is TransferState.Waiting or TransferState.Running;
    public Visibility ProgressVisibility => Active ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CancelVisibility => Active ? Visibility.Visible : Visibility.Collapsed;

    public string Status => Info.State switch
    {
        TransferState.Waiting => Loc.Get("Transfer_Waiting"),
        TransferState.Running => Loc.Format("Transfer_Progress", Size(Info.Bytes), Size(Info.TotalBytes), Info.DeviceName),
        TransferState.Done => Loc.Format(Info.Direction == TransferDirection.Outgoing ? "Transfer_Sent" : "Transfer_Received", Info.DeviceName),
        TransferState.Cancelled => Loc.Get("Transfer_Cancelled"),
        _ => Loc.Format("Transfer_Failed", Info.Error ?? "?"),
    };

    public void Refresh()
    {
        foreach (var p in new[] { nameof(Percent), nameof(Status), nameof(ProgressVisibility), nameof(CancelVisibility), nameof(Title) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
    }

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024:0.#} MB",
        _ => $"{bytes / 1024.0 / 1024 / 1024:0.##} GB",
    };
}
