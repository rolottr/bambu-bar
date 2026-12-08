using System.ComponentModel;
using BambuBar.Core.Licensing;
using BambuBar.Core;
using BambuBar.Core.App;
using BambuBar.Core.Model;

namespace BambuBar.Linux;

internal sealed partial class Shell : IDisposable
{
    private readonly Adw.Application _app;
    private readonly PrinterStore _store;
    private readonly AppSettings _settings;
    private readonly SecretStore _secrets;
    private readonly Notifier _notifier;
    private readonly bool _ephemeral;
    private readonly bool _testDesktop;
    private bool OwnsDesktop => !_ephemeral || _testDesktop;
    private readonly Licensing _license;
    private readonly Background _background = new();
    private readonly Adw.ApplicationWindow _window;
    private readonly Gtk.Box _pageHost;
    private readonly Gtk.ScrolledWindow _scroller;
    private readonly Gtk.Label _footer;
    private readonly Gtk.Label _footerState;
    private readonly Gtk.Image _footerArt;
    private string? _footerModel;
    private readonly Gtk.Label _message;
    private readonly Gtk.ListBox _nav;
    private readonly Gtk.Box _printerPicker;
    private string _pickerKey = "";
    private readonly List<Action> _updates = [];
    private readonly List<Action> _cleanup = [];
    private readonly string[] _pages = ["All Printers", "Printer", "Filament", "Menu Bar", "Notifications", "Widgets", "Settings", "Activity", "About"];
    private PrinterConfig? _setupConfig;
    private string? _error;
    private string _schema = "";
    private string _page = "Printer";
    private bool _queued, _ready, _disposed;
    private Tray? _tray;
    private DesktopPanel? _desktop;
    private Adw.ApplicationWindow? _panel;
    private readonly List<Action> _panelUpdates = [];
    private readonly List<Action> _panelCleanup = [];

    public Shell(Adw.Application app, PrinterStore store, AppSettings settings, SecretStore secrets, Notifier notifier, string[] args)
    {
        _app = app; _store = store; _settings = settings; _secrets = secrets; _notifier = notifier;
        _ephemeral = PrinterStore.IsEphemeralRun(args);
        _testDesktop = args.Contains("--test-desktop") && PrinterStore.EmulatorSettings(args) is not null;
        // Plasma's Breeze theme is not in the GNOME Flatpak runtime. Its requested
        // symbolic names otherwise become missing-image boxes in this GTK app.
        if (Platform.IsPlasma || Platform.IsOmarchy) Gtk.Settings.GetDefault()!.GtkIconThemeName = "Adwaita";
        ApplyAppearance();
        var css = Gtk.CssProvider.New(); css.LoadFromPath(Path.Combine(AppContext.BaseDirectory, "style.css"));
        Gtk.StyleContext.AddProviderForDisplay(Gdk.Display.GetDefault()!, css, 600);
        _window = Adw.ApplicationWindow.New(app);
        UpdateAppearanceClass();
        Adw.StyleManager.GetDefault().OnNotify += (_, e) => { if (e.Pspec.GetName() == "dark") UpdateAppearanceClass(); };
        WindowSize.Track(_window);
        _window.SetTitle(_testDesktop ? "Bambu Bar — Virtual printers" : "Bambu Bar"); _window.SetDefaultSize(Platform.IsOmarchy ? 960 : 1120, Platform.IsOmarchy ? 700 : 940); _window.SetSizeRequest(760, 460);
        _window.SetHideOnClose(true);
        var root = Column(0);
        var header = Adw.HeaderBar.New();
        header.SetTitleWidget(Label(_testDesktop ? "Bambu Bar — Virtual printers" : "Bambu Bar", "heading"));
        header.PackEnd(Button("application-exit-symbolic", "Quit Bambu Bar", app.Quit));
        _license = new Licensing(_ephemeral);
        var support = Button("emote-love-symbolic", Loc.T("Support this project"), () => OpenSupport(PolarConfiguration.SupportPlacement.MainWindow), true);
        var hero = Button("starred-symbolic", Loc.T("Hero Supporter"), () => Navigate("About"), true);
        support.AddCssClass("support");
        header.PackEnd(support);
        header.PackEnd(hero);
        void UpdateSupport()
        {
            support.SetVisible(!_license.HasAccess);
            hero.SetVisible(_license.HasAccess);
            _desktop?.Queue();
            if (_panel?.GetVisible() == true) BuildPanel();
            if (_ready && _page is ("About" or "Menu Bar")) Refresh();
        }
        hero.SetVisible(_license.HasAccess);
        _license.Changed += UpdateSupport;
        root.Append(header);
        var split = Row(0); split.SetVexpand(true);
        var sidebar = Column(6); sidebar.SetSizeRequest(210, -1); sidebar.AddCssClass("sidebar");
        _printerPicker = Column(6); sidebar.Append(_printerPicker);
        _nav = Gtk.ListBox.New(); _nav.SetSelectionMode(Gtk.SelectionMode.Single); _nav.AddCssClass("navigation-sidebar");
        var icons = new[] { "view-grid-symbolic", "printer-symbolic", "media-optical-symbolic", "view-dual-symbolic", "preferences-system-notifications-symbolic", "view-grid-symbolic", "emblem-system-symbolic", "document-open-recent-symbolic", "help-about-symbolic" };
        for (var i = 0; i < _pages.Length; i++)
        {
            var row = Gtk.ListBoxRow.New(); var content = Row(10);
            content.Append(Gtk.Image.NewFromIconName(icons[i])); content.Append(Label(Loc.T(_pages[i]))); row.SetChild(content); _nav.Append(row);
        }
        _nav.OnRowSelected += (_, e) => { if (e.Row is not null) Navigate(_pages[e.Row.GetIndex()]); };
        var navScroll = Gtk.ScrolledWindow.New(); navScroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic); navScroll.SetVexpand(true); navScroll.SetChild(_nav); sidebar.Append(navScroll);
        var footer = Row(10); footer.SetMarginStart(8); footer.SetMarginBottom(8);
        _footerArt = Gtk.Image.New(); _footerArt.SetPixelSize(30); footer.Append(_footerArt);
        var footerText = Column(2); _footer = Label("", "heading", "caption"); _footer.SetEllipsize(Pango.EllipsizeMode.End);
        _footerState = Label("", "muted", "caption"); footerText.Append(_footer); footerText.Append(_footerState); footer.Append(footerText); sidebar.Append(footer);
        split.Append(sidebar); split.Append(Gtk.Separator.New(Gtk.Orientation.Vertical));
        var right = Column(0); right.SetHexpand(true); right.AddCssClass("page-background");
        var scroller = _scroller = Gtk.ScrolledWindow.New(); scroller.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic); scroller.SetVexpand(true);
        scroller.GetVadjustment().OnValueChanged += (_, _) => { _store.Current?.Camera.ViewersChanged(); if (_ready) Refresh(); };
        _pageHost = Column(18); _pageHost.AddCssClass("page"); scroller.SetChild(_pageHost); right.Append(scroller);
        _message = Label("", "error"); _message.SetWrap(true); _message.SetVisible(false); _message.SetMarginBottom(12); right.Append(_message);
        split.Append(right); root.Append(split); _window.SetContent(root);
        var keys = Gtk.EventControllerKey.New(); keys.OnKeyPressed += (_, e) =>
        {
            if ((e.State & Gdk.ModifierType.ControlMask) == 0) return false;
            var shortcut = e.Keyval switch { 48 => "All Printers", 49 => "Printer", 50 => "Filament", 51 => "Widgets", 52 => "Settings", 53 => "About", 55 => "Menu Bar", 56 => "Notifications", 57 => "Activity", _ => null };
            if (shortcut is not null) { Navigate(shortcut); return true; }
            switch (e.Keyval) { case 114: _store.Refresh(); return true; case 108: _store.ToggleLight(); return true; case 113: _app.Quit(); return true; case 107: if (_store.Current is { } camera) OpenCamera(camera); return true; case 119: _window.Close(); return true; case 44: _nav.SelectRow(_nav.GetRowAtIndex(Array.IndexOf(_pages, "Settings"))); return true; }
            return false;
        }; _window.AddController(keys);
        _window.OnNotify += (_, e) => { if (e.Pspec.GetName() == "suspended") _store.Current?.Camera.ViewersChanged(); };
        _window.OnMap += (_, _) => Refresh();
        _store.CameraSettingsChanged = () => { foreach (var entry in _cameraWindows.ToArray()) if (_store.Session(entry.Key)?.ShowsCamera != true) entry.Value.Window.Close(); };
        _store.PropertyChanged += Changed;
        _store.Activity.Changed += ActivityChanged;
        ((System.Collections.Specialized.INotifyCollectionChanged)_store.Sessions).CollectionChanged += (_, _) => { SubscribeSessions(); if (_ready) Rebuild(); };
        foreach (var name in new[] { "show", "panel", "quit" })
        {
            var action = Gio.SimpleAction.New(name, null);
            action.OnActivate += (_, _) => { if (name == "quit") DesktopAction("quit", null); else if (name == "panel") ShowPanel(); else Present(); };
            app.AddAction(action);
        }
        var showPrinter = Gio.SimpleAction.New("printer", GLib.VariantType.New("s"));
        showPrinter.OnActivate += (_, e) => { var serial = e.Parameter?.GetString(out var length); if (serial is not null && _store.Session(serial) is not null) _store.Select(serial); Navigate("Printer"); Present(); }; _app.AddAction(showPrinter);
        _nav.SelectRow(_nav.GetRowAtIndex(Array.IndexOf(_pages, "Printer")));
        _window.OnCloseRequest += (_, _) => { HideMain(); return true; };
    }
    private void SubscribeSessions()
    {
        foreach (var s in _store.Sessions) { s.PropertyChanged -= Changed; s.PropertyChanged += Changed; }
    }
    private void HideMain() { _window.SetVisible(false); }
    public void PrepareQuit() => _native?.Send(new { type = "quit" });
    public void Present() { if (UseNativeUi) { PresentNative(_page); return; } if (_hyprlandPopup is not null) _panel?.SetVisible(false); Platform.Trace($"present before: disposed={_disposed} visible={_window.GetVisible()} mapped={_window.GetMapped()} suspended={_window.IsSuspended()}"); _window.Present(); Refresh(); Platform.Trace($"present after: visible={_window.GetVisible()} mapped={_window.GetMapped()}"); }
    public void ShowQuickView() => ShowPanel();
    public void Started() { _ready = true; SubscribeSessions(); Rebuild(); if (OwnsDesktop || UseNativeUi) { _desktop = new DesktopPanel(_store, _settings, DesktopAction, () => _license.HasAccess); _desktop.Published += QueueNative; if (OwnsDesktop) _ = StartDesktop(); StartNativeUi(); } _tray = new Tray(_store, ShowPanelAt, Present, () => DesktopAction("quit", null), action => DesktopAction(action, _store.Current)); _ = StartTray(); if (!_ephemeral && _store.IsConfigured) _ = RequestBackground(); if (_pendingCommand is { } command) { _pendingCommand = null; var completion = _pendingCompletion; _pendingCompletion = null; HandleCommand(command, completion); } }
    private async Task StartDesktop() { try { await _desktop!.Start(); } catch (Exception) { Platform.Log("Native desktop panel unavailable; standard tray remains available."); } }
    private void DesktopAction(string action, PrinterSession? session)
    {
        switch (action)
        {
            case "select": break;
            case "show": Navigate("Printer"); Present(); break;
            case "widgets": Navigate("Widgets"); Present(); break;
            case "support-panel": OpenSupport(PolarConfiguration.SupportPlacement.MenuPanel); break;
            case "support-menu": OpenSupport(PolarConfiguration.SupportPlacement.AppMenu); break;
            case "license": Navigate("About"); Present(); break;
            case "dismiss-issue" when session?.Status?.MostSevereIssue is { } issue: session.Dismiss(issue); break;
            // Carries the code the panel showed, so a report that changed meanwhile can't ignore a different one.
            case var ignore when ignore.StartsWith("ignore-issue:", StringComparison.Ordinal) && session?.Status?.MostSevereIssue is { } shown && shown.Id == ignore[13..]:
                _store.Ignore(shown, session.Id); Rebuild(); break;
            case "settings": Navigate("Settings"); Present(); break;
            case "filament": Navigate("Filament"); Present(); break;
            case "fleet": Navigate("All Printers"); Present(); break;
            case "quit": PrepareQuit(); GLib.Functions.TimeoutAdd(200, 100, () => { _app.Quit(); return false; }); break;
            case "refresh": session?.Refresh(); break;
            case "camera" when session?.ShowsCamera == true && session.IsOnline: OpenCamera(session); break;
            case "light" when session?.IsOnline == true && (session.Config.Model?.HasChamberLight == true || session.Status?.ChamberLightOn is not null): session.ToggleLight(); break;
            case "pause" when _store.ShowPrinterActions && session?.IsOnline == true && session.Status is { ControlsLocked: false, State: JobState.Printing }: session.Pause(); break;
            case "resume" when _store.ShowPrinterActions && session?.IsOnline == true && session.Status is { ControlsLocked: false, State: JobState.Paused }: session.Resume(); break;
            case var speed when speed.StartsWith("speed:", StringComparison.Ordinal) && int.TryParse(speed[6..], out var raw) && Enum.IsDefined(typeof(SpeedLevel), raw) && _store.ShowPrinterActions && session?.IsOnline == true && session.Status is { ControlsLocked: false }: session.SetSpeed((SpeedLevel)raw); break;
            case "stop-confirmed" when _store.ShowPrinterActions && session?.IsOnline == true && session.Status is { ControlsLocked: false } confirmed && confirmed.State.IsActive(): session.StopPrint(); break;
            case "stop" when _store.ShowPrinterActions && session?.IsOnline == true && session.Status is { ControlsLocked: false } s && s.State.IsActive():
                if (_store.ConfirmStop) { Present(); Confirm(Loc.T("Stop this print?"), s.JobName, Loc.T("Stop"), session.StopPrint); }
                else session.StopPrint();
                break;
        }
    }
    private async Task RequestBackground()
    {
        try { if (await _background.Request(_settings.Get("openAtLogin", false))) await _background.Status(Loc.T("Printers")); }
        catch (Exception) { /* Launcher and optional SNI remain usable when a portal is absent. */ }
    }
    private async Task StartTray() { try { await TrayPlacement.ReadCoordinateMode(); await _tray!.Start(); } catch (Exception) { Console.Error.WriteLine("Tray host unavailable; launcher remains available."); } }
    private string Schema => _store.Current is { } s ? $"{s.Id}:{s.Config.Model?.Code}:{s.Status?.SecondNozzle is not null}:{s.Status?.Chamber is not null}:{s.Status?.DoorOpen is not null}:{s.Status?.ChamberLightOn is not null}:{s.Status?.NozzleDiameter is not null}:{s.Status?.AuxFan is not null}:{s.Status?.LeftAuxFan is not null}:{s.Status?.ExhaustFan is not null}:{s.Status?.CirculationFan is not null}:{s.Status?.HeatbreakFan is not null}:" + string.Join(',', s.Status?.AllSpools.Select(p => p.Id) ?? []) : "";
    private string _panelSchema = "";
    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed) return;
        QueueNative();
        if (e.PropertyName == nameof(PrinterStore.SelectedSerial)) { Rebuild(); if (_panel is not null) BuildPanel(); }
        if (!_window.GetVisible() && _panel?.GetVisible() != true) return;
        if (_queued) return; _queued = true;
        GLib.Functions.IdleAdd(200, () => { _queued = false; if (!_disposed) Refresh(); return false; });
    }
    private void Refresh()
    {
        if (_panel?.GetVisible() == true && _panelSchema != Schema) BuildPanel();
        if (_ready && _schema != Schema) { Rebuild(); return; }
        _nav.GetRowAtIndex(0)?.SetVisible(_store.HasMultiplePrinters);
        _printerPicker.SetVisible(_store.HasMultiplePrinters);
        _footer.GetParent()?.GetParent()?.SetVisible(!_store.HasMultiplePrinters);
        var pickerKey = _store.SelectedSerial + string.Join('|', _store.Sessions.Select(s => s.Id + s.Config.Name));
        if (_pickerKey != pickerKey)
        {
            _pickerKey = pickerKey;
            while (_printerPicker.GetFirstChild() is { } child) _printerPicker.Remove(child);
            if (_store.HasMultiplePrinters)
            {
                var sessions = _store.Sessions.ToArray();
                var picker = Gtk.DropDown.NewFromStrings(sessions.Select(s => s.Config.Name).ToArray());
                picker.SetSelected((uint)Math.Max(0, Array.FindIndex(sessions, s => s.Id == _store.SelectedSerial)));
                picker.OnNotify += (_, e) => { if (e.Pspec.GetName() == "selected" && picker.GetSelected() < sessions.Length) _store.Select(sessions[(int)picker.GetSelected()].Id); };
                _printerPicker.Append(picker);
            }
        }
        _footer.SetText(_store.IsConfigured ? _store.PrinterName : Loc.T("No printer set up"));
        _footerState.SetText(_store.Current?.ShortState ?? "");
        var model = _store.Current?.Config.Model?.Shape.AssetName();
        if (_footerModel != model) { _footerModel = model; if (model is not null) _footerArt.SetFromFile(Assets.PathOf("Printers", model + "-body.png")); else _footerArt.Clear(); }
        if (_window.GetVisible()) foreach (var update in _updates.ToArray()) update();
        if (_panel?.GetVisible() == true) foreach (var update in _panelUpdates.ToArray()) update();
        if (_store.Toast is { } toast) { _message.SetText(toast.Message); _message.SetVisible(true); }
        else { _message.SetText(_error ?? ""); _message.SetVisible(_error is not null); }
    }
    private void BeginSetup(PrinterConfig? config = null) { _setupConfig = config; Navigate("Setup"); }
    private void Navigate(string page)
    {
        if (page == "Printers") page = "Printer"; // Older launchers used the management page.
        if (page == "All Printers" && !_store.HasMultiplePrinters) page = "Printer";
        var index = Array.IndexOf(_pages, page);
        if (index >= 0 && _nav.GetSelectedRow()?.GetIndex() != index) { _nav.SelectRow(_nav.GetRowAtIndex(index)); return; }
        var changed = _page != page;
        if (changed) _error = null;
        if (changed && page == "Activity") ResetActivityView();
        _page = page; Rebuild();
        if (changed) _scroller.GetVadjustment().SetValue(0);
    }
    private void Rebuild()
    {
        if (UseNativeUi) { QueueNative(); return; }
        if (_page == "All Printers" && !_store.HasMultiplePrinters) { Navigate("Printer"); return; }
        _schema = Schema;
        foreach (var clean in _cleanup) clean(); _cleanup.Clear(); _updates.Clear();
        while (_pageHost.GetFirstChild() is { } child) _pageHost.Remove(child);
        if (_page == "Setup") SetupPage();
        else if (_page == "Printer") { if (_store.IsConfigured) PrinterPage(); else SetupPage(); }
        else if (_page == "Filament") FilamentPage();
        else if (_page == "All Printers") FleetPage();
        else if (_page == "Notifications") NotificationsPage();
        else if (_page == "Settings") SettingsPage();
        else if (_page is "Menu Bar" or "Quick view") QuickViewPage();
        else if (_page == "Widgets") WidgetsPage();
        else if (_page == "Activity") ActivityPage();
        else AboutPage();
        Refresh();
    }
    public void Error(string message) { _nativeError = message; QueueNative(); _error = message; _message.SetText(message); _message.SetVisible(true); }
    private void Async(Func<Task> work) { _ = Execute(); async Task Execute() { try { await work(); } catch (Exception e) { Error(e.Message); } } }
    private void OpenSupport(PolarConfiguration.SupportPlacement placement) => Open(PolarConfiguration.SupportUrl(placement, "app_linux").ToString());
    private void Open(string uri) => Gtk.Functions.ShowUri(_window, uri, 0);
    private static Gtk.Box Column(int gap = 12) => Gtk.Box.New(Gtk.Orientation.Vertical, gap);
    private static Gtk.Box Row(int gap = 12) => Gtk.Box.New(Gtk.Orientation.Horizontal, gap);
    private static Gtk.Label Label(string text, params string[] css)
    {
        var label = Gtk.Label.New(text); label.SetXalign(0); label.SetSelectable(false);
        foreach (var c in css) label.AddCssClass(c); return label;
    }
    private static Gtk.Button Button(string icon, string title, Action action, bool text = false)
    {
        var button = Gtk.Button.New(); button.SetTooltipText(title); button.AddCssClass("control");
        if (text) { var box = Row(7); box.SetHalign(Gtk.Align.Center); box.Append(Gtk.Image.NewFromIconName(icon)); box.Append(Label(title)); button.SetChild(box); }
        else button.SetChild(Gtk.Image.NewFromIconName(icon));
        button.OnClicked += (_, _) => action(); return button;
    }
    private Gtk.Box Header(string title, string? subtitle = null)
    {
        var row = Row(); var text = Column(3); text.SetHexpand(true); text.Append(Label(title, "page-title"));
        if (subtitle is not null) { var detail = Label(subtitle, "muted"); detail.SetWrap(true); text.Append(detail); } row.Append(text); _pageHost.Append(row); return row;
    }
    private static Gtk.Box Module(params Gtk.Widget[] children)
    {
        var box = Column(12); box.AddCssClass("module"); foreach (var c in children) box.Append(c); return box;
    }
    private Gtk.Label Live(Func<string> value, List<Action>? updates = null, params string[] css)
    {
        var label = Label(value(), css); (updates ?? _updates).Add(() => label.SetText(value())); return label;
    }
    private void Detail(Gtk.Box box, string title, Func<string> value, string? icon = null)
    {
        var row = Row(8); row.AddCssClass("detail-row");
        if (icon is not null) { var glyph = DetailIcon(icon); glyph.AddCssClass("muted"); row.Append(glyph); }
        var key = Label(Loc.T(title), "muted"); row.Append(key);
        var text = Live(value, null, "heading"); text.SetHexpand(true); text.SetXalign(1); text.SetWrap(true); text.SetJustify(Gtk.Justification.Right); row.Append(text); box.Append(row);
    }
    private void Toggle(Gtk.Box box, string title, bool value, Action<bool> set)
    {
        var row = Row(); row.AddCssClass("list-row"); var label = Label(Loc.T(title)); label.SetHexpand(true); label.SetWrap(true); row.Append(label);
        var toggle = Gtk.Switch.New(); toggle.SetActive(value); toggle.SetValign(Gtk.Align.Center);
        toggle.OnNotify += (_, e) => { if (e.Pspec.GetName() == "active") { try { set(toggle.GetActive()); } catch (Exception ex) { Error(ex.Message); toggle.SetActive(!toggle.GetActive()); } } };
        row.Append(toggle); box.Append(row);
    }
    private void Confirm(string title, string detail, string confirm, Action action)
    {
        var dialog = Adw.MessageDialog.New(_window, title, detail); dialog.AddResponse("cancel", Loc.T("Cancel")); dialog.AddResponse("confirm", confirm);
        dialog.SetResponseAppearance("confirm", Adw.ResponseAppearance.Destructive); dialog.SetDefaultResponse("cancel"); dialog.SetCloseResponse("cancel");
        dialog.OnResponse += (_, e) => { if (e.Response == "confirm") action(); }; dialog.Present();
    }
    public void Dispose()
    {
        if (_disposed) return; Platform.Trace("shell dispose"); _disposed = true;
        foreach (var clean in _cleanup) clean();
        foreach (var clean in _panelCleanup) clean();
        foreach (var camera in _cameraWindows.Values.ToArray()) { camera.Surface.Dispose(); camera.Window.Destroy(); }
        _nativeCamera?.Dispose(); _native?.Dispose(); _hyprlandPopup?.Dispose(); _omarchyTheme?.Dispose(); _secrets.Dispose(); _background.Dispose(); _license.Dispose(); _desktop?.Dispose(); _tray?.Dispose(); _store.PropertyChanged -= Changed; _store.Activity.Changed -= ActivityChanged; _store.Dispose();
    }
}
