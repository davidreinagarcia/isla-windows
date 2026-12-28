using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Winisland.Services;
using Forms = System.Windows.Forms;

namespace Winisland;

public partial class App : Application
{
    private Mutex? _instance;
    private bool _ownsMutex;
    private EventWaitHandle? _settingsSignal;
    private RegisteredWaitHandle? _settingsRegistration, _quitRegistration;
    private EventWaitHandle? _quitSignal;
    private Forms.NotifyIcon? _tray;
    private Forms.ContextMenuStrip? _trayMenu;
    private SettingsStore? _settings;
    private MediaService? _media;
    private PlayerVolumeService? _playerVolume;
    private ShelfUploadService? _uploads;
    private FocusTimer? _focus;
    private UpdateService? _updates;
    private static BitmapImage? _localNotificationIcon;
    private bool _exiting;
    private Island.IslandWindow? _island;
    private Island.IslandSettingsWindow? _settingsWindow;
    private Island.HotkeyService? _hotkeys;
    private Island.IslandFeatures? _features;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length == 1 && e.Args[0] == "--unregister-browser-host")
        {
            try { BrowserIntegration.Unregister(Environment.ProcessPath!); Shutdown(0); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.Text.Json.JsonException)
            { Log.Error("Unregister browser companion", ex); Shutdown(1); }
            return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--audio-test-host")
        {
            Shutdown(await AudioVerification.RunHostAsync(e.Args[1])); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--island-test") { Shutdown(Island.IslandVerification.WriteReport(e.Args[1])); return; }
        if (BackgroundVerification.IsInvocation(e.Args))
        {
            DispatcherUnhandledException += (_, args) =>
            {
                BackgroundVerification.WriteFailure(e.Args, args.Exception);
                args.Handled = true;
                Shutdown(1);
            };
        }
        if (e.Args.Contains("--control-center-test"))
        {
            Shutdown(await ControlCenterVerification.RunStandaloneAsync(this, e.Args)); return;
        }
        if (e.Args.Contains("--resource-test"))
        {
            Shutdown(await ResourceVerification.RunAsync(this, e.Args)); return;
        }
        if (e.Args.Contains("--startup-test"))
        {
            Shutdown(await StartupVerification.RunAsync(this, e.Args)); return;
        }
        if (e.Args.Contains("--self-test"))
        {
            var code = await SmokeTests.RunAsync(this, e.Args);
            Shutdown(code); return;
        }
        DispatcherUnhandledException += (_, args) => { Log.Error("Unhandled UI error", args.Exception); args.Handled = true; ShowNotification("Winisland encountered a problem. Details are saved in the local log."); };
        _settingsSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Winisland.OpenSettings");
        _instance = new Mutex(true, @"Local\Winisland.Desktop", out _ownsMutex);
        if (!_ownsMutex)
        {
            if (!e.Args.Contains("--background")) _settingsSignal.Set();
            Shutdown(); return;
        }
        _settings = new SettingsStore();
        _media = new MediaService(Dispatcher);
        _focus = new FocusTimer();
        _playerVolume = new PlayerVolumeService(Dispatcher, deferInitialization: true);
        var shelf = new FileShelf();
        _uploads = new ShelfUploadService(shelf, new UploadCredentialStore());
        _updates = new UpdateService(Dispatcher);
        _updates.InstallStarted += (_, _) => Shutdown();
        // The compositor draws the moving parts. The text and controls on top are
        // small, and drawing them in software saves a whole Direct3D device.
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _island = new Island.IslandWindow(_settings, _media);
        _island.SettingsRequested += OpenSettings;
        _island.ContentRendered += OnFirstIslandRendered;
        _hotkeys = new Island.HotkeyService(_settings);
        _hotkeys.Add(settings => settings.HotkeyIsland, () => _island?.Toggle());
        MainWindow = _island;
        _features = new Island.IslandFeatures(_settings, _island, _hotkeys, shelf, Dispatcher);
        _features.PageChanged += page => _settingsWindow?.Reload(page);
        _features.SettingsRequested += page => { OpenSettings(); _settingsWindow!.Open(page); };
        _island.Show();
        if (e.Args.Contains("--island-debug")) Island.IslandDebug.Listen(_island, Dispatcher);
        _settingsRegistration = ThreadPool.RegisterWaitForSingleObject(_settingsSignal,
            (_, _) => Dispatcher.BeginInvoke(OpenSettings), null, Timeout.Infinite, false);
        _quitSignal = Installation.QuitSignal(); _quitSignal.Reset();
        _quitRegistration = ThreadPool.RegisterWaitForSingleObject(_quitSignal, (_, _) => Dispatcher.BeginInvoke(() => Shutdown()), null, Timeout.Infinite, true);
    }

    private async void OnFirstIslandRendered(object? sender, EventArgs e)
    {
        if (_island is null || _settings is null || _media is null) return;
        _island.ContentRendered -= OnFirstIslandRendered;
        _updates?.StartAutomaticChecks();
        await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
        if (_exiting) return;
        CreateTray();
        var firstLaunch = !_settings.Current.HasLaunched;
        if (firstLaunch)
        {
            try { _settings.Update(_settings.Current with { HasLaunched = true }); }
            catch (Exception ex) { Log.Error("Save first launch", ex); }
        }
        var args = Environment.GetCommandLineArgs();
        if (args.Contains("--settings")) OpenSettings();
        else if (firstLaunch && !args.Contains("--background")) ShowWelcome();
        _hotkeys?.Apply();
        if (firstLaunch) _island.Announce(new Island.Notice(Island.Glyphs.Settings, Island.Ink.WhiteColor(1), "La isla vive aquí", "Deja el ratón encima para abrirla", Island.IslandTab.Home, 9));
        // The installer closes by itself: this is how it says it has finished.
        else if (args.Contains("--installed")) _island.Announce(new Island.Notice(Island.Glyphs.Check, Island.Ink.WhiteColor(1), "Todo listo", "Ya tienes la última versión", Island.IslandTab.Home, 6));
        ReleaseMemory();
        var mediaStartup = _media.InitializeAsync();
        await Task.WhenAll(mediaStartup, Task.Run(() =>
        {
            if (_settings.Current.StartWithWindows)
                try { StartupRegistration.EnsureEnabled(); }
                catch (Exception ex) { Log.Error("Refresh sign-in task", ex); }
        }));
    }

    // Starting reads some 60 MB of the executable that is never needed again, and the
    // settings leave theirs behind too. Hand those pages back once; Windows keeps them cached if anything does want them.
    private void ReleaseMemory()
    {
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(10) };
        timer.Tick += (_, _) =>
        {
            timer.Stop(); if (_settingsWindow is not null) return;
            GC.Collect(2, GCCollectionMode.Aggressive, true, true);
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            SetProcessWorkingSetSize(process.Handle, -1, -1);
        };
        timer.Start();
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint minimum, nint maximum);

    private void CreateTray()
    {
        _trayMenu = new Forms.ContextMenuStrip();
        _trayMenu.Items.Add("Abrir la isla", null, (_, _) => _island?.Expand(true));
        var styles = new Forms.ToolStripMenuItem("Estilo");
        foreach (var (id, name) in new[] { ("Floating", "Floating"), ("Glass", "Liquid Glass"), ("Notch", "Notch") })
            styles.DropDownItems.Add(new Forms.ToolStripMenuItem(name, null, (_, _) => _settings?.Update(_settings.Current with { IslandStyle = id })) { Tag = id });
        styles.DropDownOpening += (_, _) => { foreach (Forms.ToolStripMenuItem item in styles.DropDownItems) item.Checked = (string?)item.Tag == _settings?.Current.IslandStyle; };
        _trayMenu.Items.Add(styles);
        _trayMenu.Items.Add("Ajustes", null, (_, _) => OpenSettings());
        if (Installation.ShareUrl.Length > 0) _trayMenu.Items.Add("Compartir con un amigo", null, (_, _) => { OpenSettings(); _settingsWindow!.Open("share"); });
        _trayMenu.Items.Add(new Forms.ToolStripSeparator());
        _trayMenu.Items.Add("Salir", null, (_, _) => Shutdown());
        _tray = new Forms.NotifyIcon
        {
            Text = "Isla",
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application,
            ContextMenuStrip = _trayMenu,
            Visible = true
        };
        _tray.DoubleClick += (_, _) => OpenSettings();
    }

    internal Island.IslandFeatures Features => _features!;
    internal void DebugSettings(string page) { OpenSettings(); _settingsWindow!.Open(page); }
    internal void DebugTrayStyle(string id)
    {
        foreach (var item in _trayMenu!.Items.OfType<Forms.ToolStripMenuItem>().SelectMany(item => item.DropDownItems.OfType<Forms.ToolStripMenuItem>()))
            if ((string?)item.Tag == id) item.PerformClick();
    }

    internal void ShowWelcome()
    {
        if (_island is null || _settings is null) return;
        var keys = _settings.Current.HotkeyClipboard;
        var welcome = new Island.Welcome(Installation.Name, keys.Replace("+", " + ")); welcome.SettingsRequested += page => { OpenSettings(); _settingsWindow!.Open(page); };
        _island.Opened += welcome.Learnt; welcome.Closed += (_, _) => { if (_island is not null) _island.Opened -= welcome.Learnt; ReleaseMemory(); };
        welcome.Show();
    }

    private void OpenSettings()
    {
        if (_settings is null) return;
        if (_settingsWindow is { IsLoaded: true }) { _settingsWindow.WindowState = WindowState.Normal; _settingsWindow.Activate(); return; }
        _settingsWindow = new Island.IslandSettingsWindow(_settings, _hotkeys!, _features!.Pages());
        _settingsWindow.Closed += (_, _) => { _settingsWindow = null; ReleaseMemory(); };
        _settingsWindow.Show();
    }
    private void ShowNotification(string message)
    {
        if (_settings?.Current.ShowNotifications == true) _tray?.ShowBalloonTip(4000, "Winisland", message, Forms.ToolTipIcon.Info);
    }
    internal static Winisland.Models.NotchNotification CreateLocalNotification(string message)
    {
        if (_localNotificationIcon is null)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 40;
            image.UriSource = new Uri("pack://application:,,,/Assets/Winisland.png");
            image.EndInit(); image.Freeze();
            _localNotificationIcon = image;
        }
        return new Winisland.Models.NotchNotification(Guid.NewGuid().ToString("N"), "Winisland", "Winisland", message, DateTimeOffset.UtcNow, _localNotificationIcon);
    }
    protected override void OnExit(ExitEventArgs e)
    {
        _exiting = true;
        _updates?.Dispose();
        _settingsWindow?.Close(); _features?.Dispose(); _hotkeys?.Dispose(); _island?.Close(); _uploads?.Dispose(); _media?.Dispose(); _playerVolume?.Dispose(); _focus?.Dispose();
        if (_tray is not null) { _tray.Visible = false; _tray.Icon?.Dispose(); _tray.Dispose(); }
        _trayMenu?.Dispose();
        _settingsRegistration?.Unregister(null);
        _settingsSignal?.Dispose();
        _quitRegistration?.Unregister(null); _quitSignal?.Dispose();
        if (_ownsMutex) _instance?.ReleaseMutex();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
