using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using BambuBar.AppWindow;
using BambuBar.CameraViews;
using BambuBar.Core;
using BambuBar.Core.App;
using BambuBar.Core.Imaging;
using BambuBar.Core.Licensing;
using BambuBar.Core.Updates;
using BambuBar.Model3D;
using BambuBar.Notifications;
using BambuBar.Platform;
using BambuBar.Theme;
using BambuBar.Tray;
using BambuBar.TrayPanel;
using BambuBar.Widgets;
using Microsoft.Win32;

namespace BambuBar;

/// <summary>
/// Bambu Bar for Windows: a tray icon whose click opens the panel, a main window, desktop widgets drawn by a private
/// Rainmeter. Starts in the tray at sign-in (<c>--background</c>), shows its window when opened by hand. One copy per
/// session; later launches (Start menu, widget clicks, <c>bambubar://</c> links) hand their arguments over.
/// </summary>
public partial class App : Application
{
    private const int AsfwAny = -1;

    private SingleInstance? _instance;
    private PrinterStore? _store;
    private AppSettings? _settings;
    private LicenseStore? _license;
    private UpdateChecker? _updates;
    private TrayIcon? _tray;
    private PanelWindow? _panel;
    private PanelView? _panelView;
    private WidgetHost? _widgets;
    private INotifier _notifier = new NullNotifier();
    private MainWindow? _window;
    private string[] _arguments = [];
    private System.Windows.Threading.DispatcherTimer? _releaseTimer;
    private volatile bool _firewallChecksEnabled;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        CrashLog.Install(this);
        var args = e.Args;
        _arguments = args;
        var ephemeral = PrinterStore.IsEphemeralRun(args);

        // Demo and developer runs live beside the real app; everything else is one copy per session.
        if (!ephemeral)
        {
            _instance = new SingleInstance();
            if (!_instance.IsFirst)
            {
                // The running copy may bring its window or a widget's menu forward: this launch came from a click, so
                // it may hand that right on.
                AllowSetForegroundWindow(AsfwAny);
                SingleInstance.HandOver(args);
                Shutdown();
                return;
            }
            _instance.Listen(more => Dispatcher.BeginInvoke(() => Handle(more)));
        }

        var folder = AppSettings.DefaultFolder;
        _settings = new AppSettings(ephemeral ? null : Path.Combine(folder, "settings.json"));
        // Settings → Appearance, before the first view is built with it.
        AppTheme.Use(_settings);
        // The language picked in Settings, else the first of Windows' languages the catalog has.
        // Only the language shown (and English): a language change restarts the app.
        string? language = null;
        var settings = _settings;
        var strings = Strings.LoadFor(catalog => language = settings.Get<string>(WindowSettings.Language) ?? catalog.Match(CultureInfo.CurrentUICulture));
        strings.Use(language ?? "en");

        var install = AppContext.BaseDirectory;
        var background = args.Contains("--background");
        _firewallChecksEnabled = !background;
        INotifier notifier = _notifier;
        if (!ephemeral)
        {
            _widgets = new WidgetHost(install);
            _widgets.Start();
            Registration.RegisterUriScheme();
            // Toasts need the app's AppUserModelID registered and taken before the first one (P3.1, P3.7).
            AppIdentity.Register();
            notifier = _notifier = new ToastNotifier();
        }
        _store = new PrinterStore(new PrinterStore.Services
        {
            Settings = _settings,
            History = new HistoryStore(ephemeral ? null : Path.Combine(folder, "history.json")),
            Secrets = ephemeral ? new MemorySecretStore() : new CredentialStore(),
            // Written on a worker only while at least one desktop widget exists: skips PNG composition when unused.
            Widgets = _widgets is null ? null : new QueuedWidgetSink(_widgets.State, () => _widgets.HasWidgets),
            StartDiscoveryInBackground = true,
            Confirmer = new StopConfirmer(() => _panel),
            Notifier = notifier,
            Arguments = args,
        });
        if (_widgets is not null)
        {
            var widgets = _widgets;
            widgets.Changed += () => { if (widgets.HasWidgets) _store?.RefreshWidgets(); };
        }
        // Windows Firewall keeping the printers' announcements out (ledger §4 trap 5): checked once the user opens a
        // window (or on interactive launch), avoiding COM firewall rule enumeration on silent --background boot.
        if (!ephemeral)
        {
            if (_firewallChecksEnabled) Firewall.Prime();
            _store.InboundBlocked = () => _firewallChecksEnabled && Firewall.InboundBlocked();
        }
        // The camera windows keep their frames in the settings; a camera turned off or a printer forgotten closes its window.
        CameraWindow.Settings = _settings;
        _store.CameraSettingsChanged = () => CameraWindow.CloseWhereHidden(_store);
        ((System.Collections.Specialized.INotifyCollectionChanged)_store.Sessions).CollectionChanged += (_, _) => CameraWindow.CloseWhereHidden(_store);
        // Saving can fail on someone's PC (an antivirus guarding %APPDATA%, Credential Manager refusing): say so once,
        // and keep going with what's in memory.
        _store.SaveFailed += failure => Dispatcher.BeginInvoke(() => SaveFailed(failure));
        CrashLog.KeptRunning = KeptRunning;
        _store.Start();

        // The supporter license (P5.3): validated now and every 15 minutes while a key is saved; demo runs have none.
        _license = new LicenseStore(new PolarClient(), ephemeral ? new MemoryLicenseVault() : new CredentialLicenseVault());
        _license.PropertyChanged += (_, _) => { if (_panelView is not null) _panelView.ShowsSupport = !_license.HasAccess; };
        _license.Start();
        if (!ephemeral)
        {
            // Updates (ledger P5.4): Hero Supporter-only daily check of https://bambubar.app/appcast.xml (zero license
            // headers) and gated installer downloads via https://bambubar.app/api/updates/download, Ed25519-verified
            // before running. Unlicensed copies make zero update requests.
            var license = _license;
            var feed = new UpdateFeed(url: UpdateFeed.FeedOverride(_settings, args));
            _updates = new UpdateChecker(() => license.HasAccess && license.Record is not null, _settings, feed,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bambu Bar", "Updates"),
                licenseHeaders: () => UpdateDownload.HeadersIfActivated(license));
            _updates.PropertyChanged += (_, _) => Dispatcher.BeginInvoke(ShowUpdateOffer);
            license.AccessChanged += _ => Dispatcher.BeginInvoke(() => _updates?.SupporterStatusChanged());
            _updates.Start();
        }

        _tray = new TrayIcon(_store) { ShowPercent = _settings.Get(WindowSettings.TrayShowsPercent, false) };
        _tray.OpenWindow += () => ShowWindow();
        _tray.OpenPage += page => ShowWindow(page);
        // "Check for Updates…": gated on an active Hero Supporter license; Settings → Updates shows the check and result.
        if (_updates is { } updates)
        {
            _tray.CanCheckForUpdates = () => updates.CanCheckForUpdates;
            _tray.CheckForUpdates = () =>
            {
                if (!updates.CanCheckForUpdates) return;
                ShowWindow(AppPage.Settings);
                _ = updates.CheckAsync();
            };
        }
        _tray.OpenPanel += TogglePanel;
        _tray.Quit += Quit;
        _tray.ShowCamera += CameraWindow.Show;

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        // A first launch from a link (a widget, bambubar://printer/…, a toast) goes where the link says; one from a
        // widget's right-click shows that widget's menu.
        if (args.Any(IsLink)) Handle(args);
        else if (WidgetMenu.Requested(args) is not null)
            Dispatcher.InvokeAsync(() => Handle(args), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        else if (!background) ShowWindow();
        // Demo runs open the panel too, so CI's desktop screenshot shows it in place over the taskbar.
        if (args.Contains("--demo") || args.Contains("--panel"))
            Dispatcher.InvokeAsync(TogglePanel, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        // Silent sign-in (--background) stays lean in the tray: no Direct3D 11 device or off-screen panel until the
        // user clicks the tray icon (the panel opens at once with its 2D drawing and fades 3D in). Trim startup LOH
        // buffers once boot settles. Interactive launches still warm the panel ahead of the first tray click.
        if (background) ReleaseMemorySoon(TimeSpan.FromSeconds(10));
        else _ = PanelWarmup.RunAsync(_store, () => EnsurePanel()?.PrimeAsync() ?? Task.CompletedTask, TimeSpan.FromSeconds(3));
    }

    /// <summary>
    /// After the window closes, the hidden panel releases its idle 3D view, or a silent --background launch settles,
    /// transient startup/UI allocations sit in .NET's heap until a later collection. Once nothing of the app is on
    /// screen, release idle 3D/art caches and run one compacting collection to hand freed pages back to Windows.
    /// </summary>
    private void ReleaseMemorySoon(TimeSpan? delay = null)
    {
        var wait = delay ?? TimeSpan.FromSeconds(2);
        if (_releaseTimer is null)
        {
            _releaseTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            _releaseTimer.Tick += (_, _) =>
            {
                _releaseTimer.Stop();
                if (_window is not null || _panel?.IsVisible == true) return;
                Renderer3D.ReleaseIfIdle();
                PrinterArt.ClearCache();
                ArtImage.ClearCache();
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            };
        }
        _releaseTimer.Stop();
        _releaseTimer.Interval = wait;
        _releaseTimer.Start();
    }

    private static bool IsLink(string arg) => arg.StartsWith("bambubar://", StringComparison.OrdinalIgnoreCase);

    /// <summary>A left click on the tray icon: the flyout opens, or closes if it's open.</summary>
    private void TogglePanel()
    {
        if (EnsurePanel() is { } panel) panel.Toggle();
    }

    /// <summary>The tray panel, built on first use (or ahead of it by <see cref="PanelWarmup"/>).</summary>
    private PanelWindow? EnsurePanel()
    {
        if (_store is null || _settings is null) return null;
        if (_panel is null)
        {
            var view = new PanelView(_store, _settings, AppTheme.Current, animate: true) { ShowsSupport = !(_license?.HasAccess ?? false) };
            _panelView = view;
            ShowUpdateOffer();
            var panel = _panel = new PanelWindow(view);
            panel.IdleReleased += () => ReleaseMemorySoon();
            // Every button that leads out of the panel opens the window at its page.
            view.Navigate += (destination, printer) =>
            {
                panel.HidePanel();
                ShowWindow()?.View.Go(destination, printer);
            };
            view.QuitRequested += Quit;
        }
        return _panel;
    }

    /// <summary>A launch's arguments: <c>bambubar://printer/&lt;serial&gt;</c> (select it, show its page),
    /// <c>bambubar://open</c>, or just "show yourself" unless <c>--background</c>.</summary>
    private void Handle(string[] args)
    {
        // A widget's right-click: its menu at the cursor, and nothing else (P2.5).
        if (WidgetMenu.Requested(args) is { } config)
        {
            if (_widgets is not null && _store is not null) WidgetMenu.Show(_widgets, _store, config);
            return;
        }
        var link = args.FirstOrDefault(IsLink);
        if (link is not null && Uri.TryCreate(link, UriKind.Absolute, out var uri))
        {
            if (uri.Host.Equals("printer", StringComparison.OrdinalIgnoreCase))
            {
                var serial = uri.AbsolutePath.Trim('/');
                if (serial.Length > 0) _store?.Select(serial.ToUpperInvariant());
                ShowWindow(AppPage.Printer);
                return;
            }
            if (uri.Host.Equals("open", StringComparison.OrdinalIgnoreCase))
            {
                ShowWindow();
                return;
            }
        }
        if (!args.Contains("--background")) ShowWindow();
    }

    private bool _toldSaveFailed;
    private bool _toldKeptRunning;
    private bool _noticeOpen;

    /// <summary>The first time this run that a printer, access code or setting couldn't be saved.</summary>
    private void SaveFailed(Exception failure)
    {
        if (_toldSaveFailed) return;
        _toldSaveFailed = true;
        CrashLog.Write("couldn't save", failure);
        Notice(Loc.T("Bambu Bar can't save its settings", "Windows: title of the alert when the settings file or Credential Manager refuses a write"),
            Loc.F("Your printers stay connected until Bambu Bar quits, but it won't remember them or your changes. Security software that protects folders can cause this: allow Bambu Bar there, then try again.\n\nWindows said: %@",
                failure.Message));
    }

    /// <summary>The first time this run that something failed on the UI thread and the app carried on (CrashLog).</summary>
    private void KeptRunning(Exception failure)
    {
        if (_toldKeptRunning || CrashLog.Quitting) return;
        _toldKeptRunning = true;
        Notice(Loc.T("Something went wrong", "Windows: title of the alert after an unexpected error the app recovered from"),
            Loc.F("Bambu Bar ran into a problem and kept running. If something looks wrong, quit it and open it again. The details are in %@.", CrashLog.Folder));
    }

    private void Notice(string title, string detail)
    {
        if (_noticeOpen) return;
        _noticeOpen = true;
        try { Dialogs.Notice(_window is { IsVisible: true } ? _window : null, title, detail, Loc.T("OK", "Windows: the button that closes an alert")); }
        finally { _noticeOpen = false; }
    }

    /// <summary>Opens (or brings forward) the window, at <paramref name="page"/> when given.</summary>
    private MainWindow? ShowWindow(AppPage? page = null)
    {
        if (_store is null || _settings is null) return null;
        _firewallChecksEnabled = true;
        if (_window is null)
        {
            var window = new MainWindow(_store, _settings, new WindowServices
            {
                License = _license,
                Widgets = _widgets,
                ToastsEnabled = _widgets is null ? null : ToastNotifier.Enabled,
                Updates = _updates,
                InstallUpdate = InstallUpdate,
                TestNotification = () => _notifier.Post(Loc.T("Notifications are on"),
                    Loc.T("This is how Bambu Bar tells you a print finished, failed or needs you."), "bambubar-test"),
                Restart = Restart,
                TrayChanged = () => { if (_tray is not null && _settings is not null) _tray.ShowPercent = _settings.Get(WindowSettings.TrayShowsPercent, false); },
            });
            // Closed, it's let go and built again on the next open, so a hidden window doesn't follow every report.
            window.Closed += (_, _) =>
            {
                if (_window == window) _window = null;
                ReleaseMemorySoon();
            };
            _window = window;
        }
        if (page is { } p) _window.Show(p);
        _window.Present();
        return _window;
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) _store?.OnSleep();
        else if (e.Mode == PowerModes.Resume) _store?.OnWake();
    }

    /// <summary>A locked screen shows nobody the camera: its streams stop 4 s later, and come back on unlocking.</summary>
    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
            Dispatcher.BeginInvoke(() => CameraPlayer.SessionLocked(true));
        else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
            Dispatcher.BeginInvoke(() => CameraPlayer.SessionLocked(false));
    }

    /// <summary>The tray panel's "Bambu Bar X is available" row, while there's a release to offer.</summary>
    private void ShowUpdateOffer()
    {
        if (_panelView is null || _updates is null) return;
        var offered = _updates.Offered;
        var offer = offered is null
            ? null
            : new UpdateOffer(offered.DisplayVersion ?? "", InstallUpdate, _updates.RemindLater);
        if (offer?.Version == _panelView.UpdateOffer?.Version
            && (offer is null) == (_panelView.UpdateOffer is null)) return;
        _panelView.UpdateOffer = offer;
        _panelView.Refresh();
    }

    /// <summary>"Update…": downloads and verifies the release (unless it's already here), runs its installer silently
    /// and quits; the installer replaces the files and starts Bambu Bar again (/RELAUNCH=1). Strictly gated on an
    /// active Hero Supporter license. A failure shows in Settings → Updates.</summary>
    private async void InstallUpdate()
    {
        if (_updates is null || !_updates.SupportsAutomaticUpdates) return;
        var installer = _updates.Installer is { } ready && File.Exists(ready.Path) ? ready : await _updates.DownloadAsync();
        if (installer is null || !await _updates.VerifyInstallerAsync(installer))
        {
            ShowWindow(AppPage.Settings);
            return;
        }
        if (!_updates.SupportsAutomaticUpdates) return;
        try
        {
            Process.Start(new ProcessStartInfo(installer.Path, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /RELAUNCH=1") { UseShellExecute = false })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            CrashLog.Write("starting the update installer", e);
            ShowWindow(AppPage.Settings);
            return;
        }
        Quit();
    }

    private void Quit()
    {
        var waiting = _updates?.VerifyInstallerForQuit();
        Release();
        // "Download and install updates automatically": one downloaded and verified in the background installs as the
        // app quits (Sparkle's install on quit), silently and without starting it again.
        if (waiting is not null)
        {
            try { Process.Start(new ProcessStartInfo(waiting, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = false })?.Dispose(); }
            catch (System.ComponentModel.Win32Exception e) { CrashLog.Write("installing the downloaded update", e); }
        }
        Shutdown();
    }

    /// <summary>Starts a fresh copy and quits this one, so a new language takes effect (the Mac's
    /// AppLanguage.relaunch). The new copy opens its window, whatever this one was started with.</summary>
    private void Restart()
    {
        var exe = Environment.ProcessPath;
        Release();
        if (exe is not null)
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            var menu = _arguments.ToList().IndexOf("--widget-menu");
            var kept = _arguments.Where((a, i) => a != "--background" && !IsLink(a) && i != menu && i != menu + 1);
            foreach (var arg in kept) start.ArgumentList.Add(arg);
            try { Process.Start(start)?.Dispose(); }
            catch (System.ComponentModel.Win32Exception) { /* Couldn't start: the person opens it again. */ }
        }
        Shutdown();
    }

    /// <summary>Lets go of everything: the window, panel, tray icon, printers, widgets and the single-instance lock.</summary>
    private void Release()
    {
        // Each step on its own: one that fails is logged and the rest still let go (a crash on Quit helps nobody).
        CrashLog.Quitting = true;
        _releaseTimer?.Stop();
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        CrashLog.Step("cameras", CameraWindow.CloseAll);
        CrashLog.Step("window", () => _window?.Close());
        CrashLog.Step("panel", () => _panel?.Quit());
        CrashLog.Step("3d", Renderer3D.DisposeEffects);
        CrashLog.Step("updates", () => _updates?.Stop());
        CrashLog.Step("license", () => _license?.Stop());
        // The printers before the tray icon, which shows their state to the end.
        CrashLog.Step("printers", () => _store?.Dispose());
        CrashLog.Step("tray", () => _tray?.Dispose());
        // Widgets close with the app (O5).
        CrashLog.Step("widgets", () => _widgets?.Dispose());
        CrashLog.Step("single instance", () => _instance?.Dispose());
        _instance = null;
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);
}
