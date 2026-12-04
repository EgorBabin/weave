using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using QRCoder;
using Weave.Core;
using Weave.Core.Features;
using Weave.Core.Net;
using Weave.Core.Protocol;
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
    private bool _ringing;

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

    private PeerSession? Phone => Host.Sessions.FirstOrDefault();

    public void Refresh()
    {
        var online = Host.Sessions.Select(s => s.Device.DeviceId).ToHashSet();
        _rows.Clear();
        foreach (var d in Host.Devices.All.OrderBy(d => d.Name))
            _rows.Add(new DeviceRow(d, online.Contains(d.DeviceId)));
        EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var phone = Phone;
        Actions.IsEnabled = phone is not null;
        if (phone is not null)
        {
            Hero.Background = (Brush)FindResource("HeroBrush");
            HeroTitle.Text = phone.Device.Name;
            HeroStatus.Text = Loc.Get("Hero_Connected") + " · " + (phone.Connection.Transport == "bluetooth" ? "Bluetooth" : "LAN");
        }
        else
        {
            Hero.Background = (Brush)FindResource("HeroIdleBrush");
            var known = Host.Devices.All.FirstOrDefault();
            HeroTitle.Text = known?.Name ?? Loc.Get("Hero_NoPhone");
            HeroStatus.Text = Loc.Get(known is null ? "Hero_PairHint" : "Hero_Offline");
            if (_ringing) SetRinging(false);
        }
        UpdateBattery();
    }

    public void UpdateBattery()
    {
        var phone = Phone;
        var b = phone is null ? null : _app.PhoneInfo.Battery(phone.Device.DeviceId);
        BatteryRow.Visibility = b is null ? Visibility.Collapsed : Visibility.Visible;
        if (b is null) return;
        BatteryFill.Width = Math.Max(2, 26 * b.Level / 100.0);
        BatteryText.Text = $"{b.Level}%" + (b.Charging ? "  ⚡" : "");
    }

    // ---------- Actions ----------

    private void OnSendFiles(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Multiselect = true, Title = Loc.Get("Act_SendFiles") };
        if (dlg.ShowDialog(this) == true) _app.SendFiles(dlg.FileNames);
    }

    private void OnToggleLink(object sender, RoutedEventArgs e)
    {
        var show = LinkPanel.Visibility != Visibility.Visible;
        LinkPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        // Prefill with a link from the PC clipboard: the usual reason to open this.
        try
        {
            if (Clipboard.ContainsText() && Clipboard.GetText().Trim() is { } t && Uri.IsWellFormedUriString(t, UriKind.Absolute))
                LinkBox.Text = t;
        }
        catch (System.Runtime.InteropServices.COMException) { }
        LinkBox.Focus();
        LinkBox.SelectAll();
    }

    private async void OnSendLink(object sender, RoutedEventArgs e)
    {
        var text = LinkBox.Text.Trim();
        if (text.Length == 0 || Phone is not { } phone) return;
        var isUrl = Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
        await _app.PhoneInfo.OpenLinkAsync(phone, isUrl ? text : "", isUrl ? null : text);
        LinkBox.Clear();
        LinkPanel.Visibility = Visibility.Collapsed;
        _app.Notify(Loc.Format("Link_Sent", phone.Device.Name));
    }

    private async void OnRing(object sender, RoutedEventArgs e)
    {
        if (Phone is not { } phone) return;
        SetRinging(!_ringing);
        await _app.PhoneInfo.RingAsync(phone, _ringing);
        if (_ringing) _ = Task.Delay(TimeSpan.FromSeconds(30)).ContinueWith(_ => Dispatcher.BeginInvoke(() => SetRinging(false)));
    }

    private void SetRinging(bool ringing)
    {
        _ringing = ringing;
        RingTitle.Text = Loc.Get(ringing ? "Act_FindStop" : "Act_Find");
    }

    public void OnWatchingChanged(string device, bool watching)
    {
        WatchPanel.Visibility = watching ? Visibility.Visible : Visibility.Collapsed;
        WatchText.Text = Loc.Format("Watch_Active", device);
    }

    private void OnStopWatching(object sender, RoutedEventArgs e) => _app.Remote.StopAll();

    private void OnResetRemote(object sender, RoutedEventArgs e)
    {
        _app.UpdateSettings(_app.Settings with { RemoteAccess = [] });
        _app.Notify(Loc.Get("Set_RemoteResetDone"));
    }

    // ---------- Pairing ----------

    public void StartPairing()
    {
        HomeTab.IsSelected = true;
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
        var ok = e.Data.GetDataPresent(DataFormats.FileDrop) && Phone is not null;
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
        BotEnabled.IsChecked = s.Telegram.Enabled;
        BotToken.Password = s.Telegram.Token ?? "";
        BotUser.Text = s.Telegram.Username ?? "";
        OnBotStatus(_app.Bot.Status, _app.Bot.Status.StartsWith('@'));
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

    private async void OnSaveBot(object sender, RoutedEventArgs e)
    {
        var user = BotUser.Text.Trim().TrimStart('@');
        var token = BotToken.Password.Trim();
        var enabled = BotEnabled.IsChecked == true;
        if (enabled && (user.Length == 0 || token.Length == 0))
        {
            BotStatus.Text = Loc.Get("Bot_Missing");
            return;
        }
        BotForm.IsEnabled = false;
        try
        {
            await _app.Bot.StopAsync();
            var old = _app.Settings.Telegram;
        // A new username or token means a new owner: forget the bound user id.
            var keepId = string.Equals(old.Username, user, StringComparison.OrdinalIgnoreCase) && old.Token == token;
            _app.UpdateSettings(_app.Settings with
            {
                Telegram = new TelegramSettings { Enabled = enabled, Token = token, Username = user, UserId = keepId ? old.UserId : null },
            });
            _app.Bot.Start();
        }
        finally { BotForm.IsEnabled = true; }
    }

    public void OnBotStatus(string status, bool ok)
    {
        BotStatus.Text = status switch
        {
            "off" => Loc.Get("Bot_Off"),
            "starting" => Loc.Get("Bot_Starting"),
            "bad_token" => Loc.Get("Bot_BadToken"),
            "offline" => Loc.Get("Bot_Offline"),
            _ => Loc.Format("Bot_Running", status),
        };
        BotStatus.Foreground = (Brush)FindResource(ok || status is "off" or "starting" ? "TextFillColorSecondaryBrush" : "SystemFillColorCriticalBrush");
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
