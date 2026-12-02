using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Microsoft.Win32;
using Weave.App.Platform;
using Weave.Core;
using Weave.Core.Features;

namespace Weave.App;

public partial class App : Application
{
    private const string InstanceMutexName = @"Local\Weave.App.Instance";
    private const string ShowEventName = @"Local\Weave.App.Show";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private static readonly ImageSource IconOnline = LoadIcon("weave.ico");
    private static readonly ImageSource IconOffline = LoadIcon("weave-off.ico");

    private Mutex? _instanceMutex;
    private volatile bool _quitting;
    private EventWaitHandle? _showEvent;
    private readonly CancellationTokenSource _appCts = new();
    private TaskbarIcon? _tray;
    private MenuItem? _cancelTimerItem;
    private MenuItem? _stopWatchItem;
    private MainWindow? _window;
    private string? _lastReceivedFolder;
    private bool _dndWarned;

    public static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Weave");

    public static string Version { get; } =
        typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+')[0] ?? "0.0.0";

    public WeaveHost Host { get; private set; } = null!;
    public AppSettings Settings { get; private set; } = new();
    public FileTransfer Files { get; private set; } = null!;
    public PowerControl Power { get; private set; } = null!;
    public PhoneFeature PhoneInfo { get; private set; } = null!;
    public RemoteScreen Remote { get; private set; } = null!;
    public TelegramBot Bot { get; private set; } = null!;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var sendPaths = SendPathsFrom(e.Args);

        if (!AcquireSingleInstance(sendPaths))
        {
            Shutdown();
            return;
        }
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) => Dispatcher.BeginInvoke(ShowMainWindow), null, -1, false);

        Log.Init(Path.Combine(DataDir, "logs"));
        Log.Info($"Weave {Version} starting");
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Unhandled UI exception", args.Exception);
            args.Handled = true;
        };

        var firstRun = !File.Exists(Path.Combine(DataDir, "features.json"));
        Settings = AppSettings.Load(DataDir);
        if (firstRun)
        {
            // Like any companion app: start with Windows by default (tray menu → "Start with Windows" to turn off).
            SetStartup(true);
            Settings.Save(DataDir);
        }
        Host = new WeaveHost(DataDir, Version);
        Host.SessionsChanged += () => Dispatcher.BeginInvoke(UpdateTray);
        // No toast on every (re)connect: the tray icon colour already says it.
        Host.Devices.Changed += () => Dispatcher.BeginInvoke(UpdateTray);
        CreateFeatures();
        Log.Info($"Focus platform: DND={Core.Platform.QuietHours.GetActive()?.ToString() ?? "unreadable"}, muted={Core.Platform.SystemAudio.GetMute()?.ToString() ?? "unknown"}");
        CreateTray();

        try
        {
            await Host.StartAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Server start failed", ex);
            MessageBox.Show(Loc.Format("Error_Start", Host.Settings.Port, ex.Message), "Weave",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }

        Bot.Restart();
        ShellIntegration.Register(Loc.Get("Shell_SendToPhone"));
        ShellIntegration.Listen(files => Dispatcher.BeginInvoke(() => SendFiles(files)), _appCts.Token);

        UpdateTray();
        if (Host.Devices.All.Count == 0 || e.Args.Contains("--show")) ShowMainWindow();
        if (sendPaths.Count > 0) SendFiles(sendPaths);
    }

    private void CreateFeatures()
    {
        Files = new FileTransfer(Host, () => Settings.SaveFolder);
        Files.Updated += t => Dispatcher.BeginInvoke(() => OnTransferUpdated(t));
        _ = new ScreenFeature(Host, Files);

        var clipboard = new ClipboardSync(Host, new WpfClipboard(), () => Settings.ClipboardSync);
        clipboard.Received += _ => { }; // silent by design

        var focus = new FocusSync(Host, new WindowsFocusPlatform(), () => Settings.Focus);
        focus.Warning += _ => Dispatcher.BeginInvoke(() =>
        {
            if (_dndWarned) return; // say it once per run, not on every sync
            _dndWarned = true;
            Notify(Loc.Get("Notify_DndUnavailable"));
        });

        PhoneInfo = new PhoneFeature(Host);
        PhoneInfo.BatteryChanged += (_, _) => Dispatcher.BeginInvoke(() => { UpdateTray(); _window?.UpdateBattery(); });
        PhoneInfo.LowBattery += (name, level) => Dispatcher.BeginInvoke(() => Notify(Loc.Format("Notify_LowBattery", name, level)));

        Remote = new RemoteScreen(Host,
            deviceId => Settings.RemoteAccess.TryGetValue(deviceId, out var a) ? a : RemoteAccess.Ask,
            session => Dispatcher.InvokeAsync(() => AskRemoteAccess(session)).Task);
        Remote.WatchingChanged += (device, watching) => Dispatcher.BeginInvoke(() =>
        {
            if (_stopWatchItem is not null) _stopWatchItem.Visibility = watching ? Visibility.Visible : Visibility.Collapsed;
            _window?.OnWatchingChanged(device, watching);
            if (watching) Notify(Loc.Format("Notify_Watching", device));
            UpdateTray();
        });

        Power = new PowerControl(Host, new WindowsPowerPlatform());

        Bot = new TelegramBot(new System.Net.Http.HttpClient(), new AppTelegramActions(this),
            () => Settings.Telegram,
            t => UpdateSettings(Settings with { Telegram = t })); // synchronous: the binding must stick before the next update
        Bot.StatusChanged += (status, ok) => Dispatcher.BeginInvoke(() => _window?.OnBotStatus(status, ok));
        Power.TimerChanged += t => Dispatcher.BeginInvoke(() => OnTimerChanged(t));
        Power.TimerWarning += t => Dispatcher.BeginInvoke(() =>
            Notify(Loc.Format(t.Action == "sleep" ? "Timer_WarnSleep" : "Timer_WarnShutdown", t.At.ToLocalTime())));
    }

    private RemoteAccess AskRemoteAccess(Core.Net.PeerSession session)
    {
        var dlg = new ConsentWindow(session.Device.Name);
        var answer = dlg.ShowDialog() == true ? dlg.Result : RemoteAccess.Deny;
        UpdateSettings(Settings with { RemoteAccess = new(Settings.RemoteAccess) { [session.Device.DeviceId] = answer } });
        return answer;
    }

    public void UpdateSettings(AppSettings settings)
    {
        Settings = settings;
        settings.Save(DataDir);
    }

    /// <summary>Sends files to the first connected phone.</summary>
    public void SendFiles(IReadOnlyList<string> paths)
    {
        var target = Host.Sessions.FirstOrDefault(s => s.Supports(Core.Protocol.Capabilities.Files));
        if (target is null)
        {
            Notify(Loc.Get("Send_NoPhone"));
            return;
        }
        Files.Send(target, paths);
        ShowMainWindow();
    }

    private void OnTransferUpdated(TransferInfo t)
    {
        _window?.OnTransferUpdated(t);
        if (t.Direction == TransferDirection.Incoming && t.State == TransferState.Done && t.Purpose == "files")
        {
            _lastReceivedFolder = Path.GetDirectoryName(t.SavedPaths.FirstOrDefault());
            Notify(t.Files.Count == 1
                ? Loc.Format("Notify_ReceivedOne", t.Files[0].Name, t.DeviceName)
                : Loc.Format("Notify_ReceivedMany", t.Files.Count, t.DeviceName));
        }
        else if (t.State == TransferState.Failed && t.Purpose == "files")
        {
            Notify(Loc.Format("Notify_TransferFailed", t.Error ?? "?"));
        }
    }

    private void OnTimerChanged(PowerTimer? timer)
    {
        if (_cancelTimerItem is not null)
        {
            _cancelTimerItem.Visibility = timer is null ? Visibility.Collapsed : Visibility.Visible;
            if (timer is not null)
                _cancelTimerItem.Header = Loc.Format("Tray_CancelTimer", Loc.Get("Timer_Action_" + timer.Action), timer.At.ToLocalTime());
        }
        _window?.OnTimerChanged(timer);
        if (timer is not null)
            Notify(Loc.Format("Notify_TimerSet", Loc.Get("Timer_Action_" + timer.Action), timer.At.ToLocalTime()));
    }

    private static IReadOnlyList<string> SendPathsFrom(string[] args)
    {
        var i = Array.IndexOf(args, ShellIntegration.SendArg);
        return i < 0 ? [] : args.Skip(i + 1).Where(File.Exists).ToList();
    }

    /// <summary>
    /// Returns true if this is the only instance. Otherwise hands files (or a "show" request) to the running
    /// instance; if that instance is just quitting, waits for it to finish and takes over.
    /// </summary>
    private bool AcquireSingleInstance(IReadOnlyList<string> sendPaths)
    {
        _instanceMutex = new Mutex(false, InstanceMutexName);
        try
        {
            if (_instanceMutex.WaitOne(0)) return true;
            if (sendPaths.Count > 0 && ShellIntegration.ForwardToRunningInstance(sendPaths)) return false;
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out var ev))
            {
                ev.Set();
                ev.Dispose();
            }
            return _instanceMutex.WaitOne(TimeSpan.FromSeconds(5));
        }
        catch (AbandonedMutexException)
        {
            return true; // previous instance died without releasing it
        }
    }

    public void ShowMainWindow()
    {
        if (_quitting) return;
        _window ??= new MainWindow(this);
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    public void ShowPairing()
    {
        ShowMainWindow();
        _window!.StartPairing();
    }

    public void Notify(string text)
    {
        try { _tray?.ShowNotification("Weave", text, NotificationIcon.None); }
        catch (Exception e) { Log.Warn($"Tray notification failed: {e.Message}"); }
    }

    private void CreateTray()
    {
        var menu = new ContextMenu();
        menu.Items.Add(MenuItem(Loc.Get("Tray_Open"), ShowMainWindow, bold: true));
        menu.Items.Add(MenuItem(Loc.Get("Tray_Pair"), ShowPairing));
        _cancelTimerItem = MenuItem("", () => Power.Cancel());
        _cancelTimerItem.Visibility = Visibility.Collapsed;
        menu.Items.Add(_cancelTimerItem);
        _stopWatchItem = MenuItem(Loc.Get("Watch_Stop"), () => Remote.StopAll());
        _stopWatchItem.Visibility = Visibility.Collapsed;
        menu.Items.Add(_stopWatchItem);
        menu.Items.Add(new Separator());
        var startup = new MenuItem { Header = Loc.Get("Tray_Startup"), IsCheckable = true, IsChecked = IsStartupEnabled() };
        startup.Click += (_, _) => SetStartup(startup.IsChecked);
        menu.Items.Add(startup);
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem(Loc.Get("Tray_Exit"), () => _ = QuitAsync()));

        _tray = new TaskbarIcon
        {
            IconSource = IconOffline,
            ToolTipText = "Weave",
            ContextMenu = menu,
            NoLeftClickDelay = true,
        };
        _tray.TrayLeftMouseUp += (_, _) => ShowMainWindow();
        _tray.TrayBalloonTipClicked += (_, _) =>
        {
            if (_lastReceivedFolder is { } dir && Directory.Exists(dir))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            else ShowMainWindow();
        };
        // Efficiency mode (EcoQoS) would throttle the network server, so keep it off.
        _tray.ForceCreate(enablesEfficiencyMode: false);
    }

    private static MenuItem MenuItem(string header, Action onClick, bool bold = false)
    {
        var item = new MenuItem { Header = header };
        if (bold) item.FontWeight = FontWeights.SemiBold;
        item.Click += (_, _) => onClick();
        return item;
    }

    private static ImageSource LoadIcon(string name)
    {
        var img = new BitmapImage(new Uri($"pack://application:,,,/Assets/{name}"));
        img.Freeze();
        return img;
    }

    private void UpdateTray()
    {
        if (_tray is null || _quitting) return;
        var sessions = Host.Sessions;
        // Colored icon = a phone is connected, gray = nobody connected.
        var icon = sessions.Count > 0 ? IconOnline : IconOffline;
        if (!ReferenceEquals(_tray.IconSource, icon)) _tray.IconSource = icon;
        var tip = sessions.Count > 0
            ? "Weave — " + string.Join(", ", sessions.Select(s =>
                PhoneInfo.Battery(s.Device.DeviceId) is { } b ? $"{s.Device.Name} {b.Level}%{(b.Charging ? " ⚡" : "")}" : s.Device.Name))
            : "Weave — " + Loc.Get(Host.Devices.All.Count == 0 ? "Status_NoDevices" : "Status_Waiting");
        if (Remote.IsWatched) tip += " · " + Loc.Get("Tray_Watching");
        if (tip.Length > 120) tip = tip[..120]; // Shell_NotifyIcon tooltips are limited to 128 chars
        try { if (_tray.ToolTipText != tip) _tray.ToolTipText = tip; }
        catch (InvalidOperationException e) { Log.Warn($"Tray tooltip: {e.Message}"); }
        _window?.Refresh();
    }

    private static bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue("Weave") is string;
    }

    private static void SetStartup(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue("Weave", $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue("Weave", throwOnMissingValue: false);
    }

    private async Task QuitAsync()
    {
        if (_quitting) return;
        _quitting = true;
        _appCts.Cancel();
        _tray?.Dispose();
        _window?.Hide();
        // Tell phones we are leaving, but never let a slow peer keep the process alive.
        await Task.WhenAny(Host.DisposeAsync().AsTask(), Task.Delay(TimeSpan.FromSeconds(2)));
        Log.Info("Weave exiting");
        try { _instanceMutex?.ReleaseMutex(); } catch (ApplicationException) { }
        Environment.Exit(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
