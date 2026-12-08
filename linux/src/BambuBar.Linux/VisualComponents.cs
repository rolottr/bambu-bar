using System.Text;
using BambuBar.Core;
using BambuBar.Core.App;
using BambuBar.Core.Model;

namespace BambuBar.Linux;

internal sealed partial class Shell
{
    private void ApplyAppearance()
    {
        var appearance = _settings.Get("linuxAppearance", 2);
        _omarchyTheme ??= new OmarchyTheme(() => { if (!_disposed) ApplyAppearance(); });
        _omarchyTheme.Apply(EffectiveTheme == "omarchy" || (UseNativeUi && Platform.IsOmarchy), appearance);
        Adw.StyleManager.GetDefault().SetColorScheme(appearance switch
        { 1 => Adw.ColorScheme.ForceLight, 2 when EffectiveTheme == "omarchy" && _omarchyTheme.Dark is { } dark => dark ? Adw.ColorScheme.ForceDark : Adw.ColorScheme.ForceLight,
          2 => Adw.ColorScheme.Default, _ => Adw.ColorScheme.ForceDark });
        UpdateAppearanceClass();
        QueueNative();
    }
    private OmarchyTheme? _omarchyTheme;
    private static readonly string[] ThemeIds = ["system", "gnome", "kde", "bambu", "omarchy"];
    private string SelectedTheme => _settings.Get<string>("linuxTheme") is { } value && ThemeIds.Contains(value) ? value : "system";
    private string EffectiveTheme => SelectedTheme == "system" ? Platform.IsOmarchy ? "omarchy" : Platform.IsPlasma ? "kde" : "gnome" : SelectedTheme;
    private void UpdateAppearanceClass()
    {
        if (_window is not null) ApplyWindowTheme(_window);
        if (_panel is not null) ApplyWindowTheme(_panel);
        foreach (var camera in _cameraWindows.Values) ApplyWindowTheme(camera.Window);
    }
    private void ApplyWindowTheme(Gtk.Window window)
    {
        foreach (var name in new[] { "bambu-dark", "theme-native", "theme-gnome", "theme-kde", "theme-omarchy", "theme-dark" }) window.RemoveCssClass(name);
        var dark = Adw.StyleManager.GetDefault().GetDark();
        if (dark) window.AddCssClass("theme-dark");
        if (EffectiveTheme == "bambu")
        {
            if (dark) window.AddCssClass("bambu-dark");
        }
        else
        {
            window.AddCssClass("theme-native");
            window.AddCssClass("theme-" + EffectiveTheme);
        }
    }

    private static string Climate(AmsUnit? unit) => string.Join(" · ", new[]
    {
        unit?.DryingMinutesLeft is > 0 and var dry ? Loc.F("Drying · %@ left", Format.Duration(dry)) : null,
        unit?.Humidity is { } h ? Loc.F("%lld%% humidity", h) : unit?.HumidityLevel is { } level ? Loc.F("Humidity %lld of 5", level) : null,
        unit?.Temperature is { } t ? $"{t:0}°" : null,
    }.OfType<string>());

    private static Gtk.FlowBox CardGrid()
    {
        var grid = Gtk.FlowBox.New(); grid.SetSelectionMode(Gtk.SelectionMode.None); grid.SetHomogeneous(true);
        grid.SetMinChildrenPerLine(1); grid.SetMaxChildrenPerLine(4); grid.SetColumnSpacing(12); grid.SetRowSpacing(12); return grid;
    }
    private int _progressStyleId;
    private void TintProgress(Gtk.ProgressBar bar, Func<string?> color, List<Action>? updates = null)
    {
        var id = "filament-progress-" + ++_progressStyleId; bar.AddCssClass(id);
        var provider = Gtk.CssProvider.New(); var display = Gdk.Display.GetDefault()!;
        Gtk.StyleContext.AddProviderForDisplay(display, provider, 601);
        (ReferenceEquals(updates, _panelUpdates) ? _panelCleanup : _cleanup).Add(() => { Gtk.StyleContext.RemoveProviderForDisplay(display, provider); provider.Dispose(); });
        string? last = null;
        (updates ?? _updates).Add(() =>
        {
            var hex = color(); hex = hex is { Length: >= 6 } && hex[..6].All(Uri.IsHexDigit) ? hex[..6] : "FF9E69";
            if (last == hex) return; last = hex;
            provider.LoadFromString($"progressbar.{id} progress {{ background: #{hex}; }}");
        });
    }
    private Gtk.Image SpoolRing(Func<Spool?> current, int size, List<Action>? updates = null, Func<bool>? active = null)
    {
        var image = Gtk.Image.New(); image.SetPixelSize(size); image.SetSizeRequest(size, size);
        string? previous = null;
        (updates ?? _updates).Add(() =>
        {
            var s = current(); var loaded = s?.IsLoaded == true;
            var color = s?.Color ?? "888888";
            color = color.Length >= 6 && color[..6].All(Uri.IsHexDigit) ? color[..6] : "888888";
            var key = color + loaded + s?.Remain + s?.Weight + active?.Invoke(); if (previous == key) return; previous = key;
            string svg;
            if (!loaded)
            {
                svg = "<svg xmlns='http://www.w3.org/2000/svg' width='64' height='64' viewBox='0 0 64 64'><circle cx='32' cy='32' r='29' fill='none' stroke='#494b49' stroke-width='4'/><circle cx='32' cy='32' r='21' fill='none' stroke='#888888' stroke-opacity='.55' stroke-width='2.5' stroke-dasharray='5 5'/></svg>";
            }
            else
            {
                var rim = active?.Invoke() == true ? "#21cc6b" : "#91918d";
                var remaining = s?.Remain is { } percent ? $"stroke-dasharray='{Math.Clamp(percent, 0, 100) * 1.822} 183' transform='rotate(-90 32 32)'" : "";
                var hub = size >= 50 && s?.Weight is { } weight ? $"<text x='32' y='36' text-anchor='middle' font-family='sans-serif' font-size='10' font-weight='bold' fill='white'>{System.Security.SecurityElement.Escape(Format.Grams(weight))}</text>" : "<circle cx='32' cy='32' r='6' fill='#000000' fill-opacity='.48'/>";
                svg = $"<svg xmlns='http://www.w3.org/2000/svg' width='64' height='64' viewBox='0 0 64 64'><circle cx='32' cy='32' r='29' fill='none' stroke='#494b49' stroke-width='4'/><circle cx='32' cy='32' r='29' fill='none' stroke='{rim}' stroke-width='4' {remaining}/><circle cx='32' cy='32' r='22' fill='#{color}' stroke='#ffffff' stroke-opacity='.2' stroke-width='2'/>{hub}</svg>";
            }
            using var bytes = GLib.Bytes.New(Encoding.UTF8.GetBytes(svg)); image.SetFromGicon(Gio.BytesIcon.New(bytes));
            image.SetTooltipText(!loaded ? (s is null ? Loc.T("Empty slot") : $"{s.SlotName} · {Loc.T("Empty slot")}") : $"{s!.SlotName} · {s.DisplayName} · {s.RemainDetail}");
        }); return image;
    }
    private Gtk.Box SpoolCard(PrinterSession session, int id)
    {
        Spool? Current() => session.Status?.AllSpools.FirstOrDefault(s => s.Id == id);
        var card = Module(); card.AddCssClass("spool-card"); card.SetSizeRequest(145, 174);
        bool Active() => session.Status?.State.IsActive() == true && session.Status.ActiveSpool?.Id == id;
        var top = Row(); top.Append(SpoolRing(Current, 58, active: Active));
        var slot = Live(() => Current()?.SlotName ?? "—", null, "badge"); slot.SetHexpand(true); slot.SetHalign(Gtk.Align.End); slot.SetValign(Gtk.Align.Start); var identity = Column(4); identity.SetHexpand(true); identity.SetHalign(Gtk.Align.End); identity.Append(slot);
        var inUse = Label(Loc.T("In use"), "caption", "success"); identity.Append(inUse); top.Append(identity); card.Append(top);
        _updates.Add(() => { var active = Active(); inUse.SetVisible(active); if (active) card.AddCssClass("active-spool"); else card.RemoveCssClass("active-spool"); });
        var name = Live(() => Current() is { IsLoaded: true } s ? s.DisplayName : Loc.T("Empty slot"), null, "heading"); name.SetEllipsize(Pango.EllipsizeMode.End); card.Append(name);
        var maker = Live(() => Current() is { IsLoaded: true } s ? $"{s.Brand ?? "Generic"} · {s.ColorName ?? "#" + s.Color[..Math.Min(6, s.Color.Length)]}" : "", null, "muted", "caption");
        maker.SetEllipsize(Pango.EllipsizeMode.End); card.Append(maker);
        var remaining = Column(5); var amount = Row(4); var caption = Label(Loc.T("Remaining"), "caption", "muted"); caption.SetHexpand(true); amount.Append(caption);
        amount.Append(Live(() => Current()?.GramsLeft is { } grams ? Format.Grams(grams) : "", null, "caption", "heading")); remaining.Append(amount);
        var bar = Row(6); var progress = Gtk.ProgressBar.New(); TintProgress(progress, () => Current()?.Color); progress.SetHexpand(true); bar.Append(progress);
        bar.Append(Live(() => Current()?.RemainText ?? "", null, "caption", "heading")); remaining.Append(bar); card.Append(remaining);
        _updates.Add(() => { var s = Current(); remaining.SetOpacity(s?.Remain is not null ? 1 : 0); progress.SetFraction(Math.Clamp((s?.Remain ?? 0) / 100.0, 0, 1)); });
        return card;
    }
    private Gtk.Box AmsStrip(PrinterSession session, List<Action>? updates = null)
    {
        var strip = Column(10);
        foreach (var unit in session.Status?.Ams ?? [])
        {
            var card = Module(); card.AddCssClass("ams-card"); var header = Row(8);
            var title = Label(unit.Title.ToUpperInvariant(), "section-title"); title.SetHexpand(true); header.Append(title);
            var climate = Live(() => Climate(session.Status?.Ams.FirstOrDefault(a => a.Id == unit.Id)), updates, "muted", "caption");
            climate.SetEllipsize(Pango.EllipsizeMode.End); header.Append(climate); card.Append(header);
            var compact = unit.Spools.Count > 4;
            var ringSize = unit.Spools.Count > 6 ? 26 : compact ? 30 : 36;
            var row = Row(compact ? 4 : 12);
            foreach (var spool in unit.Spools) Add(spool.Id);
            if (unit == session.Status?.Ams.LastOrDefault() && session.Status.ExternalSpool is { IsLoaded: true } external)
            { row.Append(Gtk.Separator.New(Gtk.Orientation.Vertical)); Add(external.Id); }
            card.Append(row); strip.Append(card);
            void Add(int id)
            {
                Spool? Current() => session.Status?.AllSpools.FirstOrDefault(s => s.Id == id);
                var column = Column(4); column.SetHexpand(true); var ring = SpoolRing(Current, ringSize, updates, () => session.Status?.State.IsActive() == true && session.Status.ActiveSpool?.Id == id); ring.SetHalign(Gtk.Align.Center); column.Append(ring);
                var material = Live(() => Current() is { } s ? (s.IsLoaded ? s.Material : s.Label) : "—", updates, "caption", "heading"); material.SetXalign(.5f); material.SetEllipsize(Pango.EllipsizeMode.End); column.Append(material);
                var amount = Live(() => Current() is { IsLoaded: true } s ? s.AmountText : "—", updates, "caption", "muted"); amount.SetXalign(.5f); amount.SetEllipsize(Pango.EllipsizeMode.End); column.Append(amount); row.Append(column);
            }
        }
        if (session.Status?.Ams.Count == 0 && session.Status.ExternalSpool is { IsLoaded: true })
        {
            var card = Module(Label(Loc.T("External spool"), "section-title")); var row = Row();
            row.Append(SpoolRing(() => session.Status?.ExternalSpool, 36, updates));
            row.Append(Live(() => session.Status?.ExternalSpool?.DisplayName ?? "—", updates, "heading"));
            row.Append(Live(() => session.Status?.ExternalSpool?.AmountText ?? "—", updates, "muted")); card.Append(row); strip.Append(card);
        }
        return strip;
    }
    private Gtk.Box IssueCard(PrinterSession session, List<Action>? updates = null)
    {
        var card = Module(); card.AddCssClass("issue-banner"); var row = Row(10);
        row.Append(Gtk.Image.NewFromIconName("dialog-information-symbolic"));
        var text = Column(4); text.SetHexpand(true);
        var message = Live(() => session.Status?.MostSevereIssue?.Message ?? "", updates, "heading", "caption"); message.SetWrap(true); text.Append(message);
        var codeRow = Row(6); codeRow.Append(Live(() => session.Status?.MostSevereIssue?.Id ?? "", updates, "monospace", "muted", "caption"));
        codeRow.Append(Button("edit-copy-symbolic", Loc.T("Copy code"), () => { if (session.Status?.MostSevereIssue is { } issue) Gdk.Display.GetDefault()?.GetClipboard().SetText(issue.Id); }));
        var links = Row(6);
        links.Append(Button("help-browser-symbolic", "Wiki", () => { if (session.Status?.MostSevereIssue?.WikiUrl is { } url) Open(url.ToString()); }, true));
        var ignore = Button("view-conceal-symbolic", Loc.T("Ignore"), () => {
            if (session.Status?.MostSevereIssue is { } issue) { _store.Ignore(issue, session.Id); Rebuild(); }
        }, true);
        ignore.SetTooltipText(Loc.T("Never show this code for this printer. You can show it again at the bottom of the Printer page."));
        links.Append(ignore);
        // The code stays on one line; in the narrow quick view, with a long code or translation, the links wrap under it.
        var line = Gtk.FlowBox.New(); line.SetSelectionMode(Gtk.SelectionMode.None); line.SetHomogeneous(false);
        line.SetMinChildrenPerLine(1); line.SetMaxChildrenPerLine(2); line.SetColumnSpacing(6); line.SetRowSpacing(2);
        line.Append(codeRow); line.Append(links); text.Append(line);
        row.Append(text); var dismiss = Button("window-close-symbolic", Loc.T("Dismiss until the printer clears it"), () => { if (session.Status?.MostSevereIssue is { } issue) session.Dismiss(issue); }); dismiss.SetValign(Gtk.Align.Start); row.Append(dismiss); card.Append(row);
        (updates ?? _updates).Add(() => card.SetVisible(session.Status?.MostSevereIssue is not null)); return card;
    }
    private Gtk.Box TemperatureStrip(PrinterSession session, bool fans, List<Action>? updates = null)
    {
        var row = Row(10); row.SetHomogeneous(true);
        void Tile(string title, Func<string> value)
        { var heading = Row(5); heading.Append(DetailIcon(title == "Bed" ? "weather-fog-symbolic" : title == "Chamber" ? "temperature-symbolic" : "weather-clear-symbolic", 12, title == "Bed" ? "#ffb84d" : title == "Chamber" ? "#b8adb8" : "#ff7a4d")); heading.Append(Label(Loc.T(title), "muted", "caption")); var tile = Module(heading, Live(value, updates, "metric")); tile.AddCssClass("temperature-card"); tile.SetHexpand(true); row.Append(tile); }
        Tile(session.Status?.SecondNozzle is null ? "Nozzle" : "Right", () => Temp(session.Status?.Nozzle));
        if (session.Status?.SecondNozzle is not null) Tile("Left", () => Temp(session.Status?.SecondNozzle));
        Tile("Bed", () => Temp(session.Status?.Bed));
        if (session.Status?.Chamber is not null && (fans || _settings.Get(AppSettings.Keys.PanelChamber, true))) Tile("Chamber", () => $"{session.Status?.Chamber:0}°");
        if (fans)
        {
            var heading = Row(5); heading.Append(DetailIcon("sensors-fan-symbolic", 12, "#88aaff")); heading.Append(Label(Loc.T("Fans"), "muted", "caption")); var box = Module(heading); box.AddCssClass("fan-card"); box.SetSpacing(5); box.SetHexpand(true);
            var fields = new List<(string Name, Func<int?> Value)> { ("Part", () => session.Status?.PartFan) };
            if (session.Status?.AuxFan is not null) fields.Add((session.Status.LeftAuxFan is null ? "Aux" : "Aux R", () => session.Status?.AuxFan));
            if (session.Status?.LeftAuxFan is not null) fields.Add(("Aux L", () => session.Status?.LeftAuxFan));
            if (session.Status?.ExhaustFan is not null) fields.Add((session.Status.CirculationFan is null ? "Chamber" : "Exhaust", () => session.Status?.ExhaustFan));
            if (session.Status?.CirculationFan is not null) fields.Add(("Chamber", () => session.Status?.CirculationFan));
            if (session.Status?.HeatbreakFan is not null && (session.Status.AuxFan is null || session.Status.ExhaustFan is null)) fields.Add(("Hotend", () => session.Status?.HeatbreakFan));
            foreach (var field in fields)
            {
                if (field.Value() is null) continue;
                var line = Row(6); var label = Label(Loc.T(field.Name), "muted", "caption"); label.SetSizeRequest(46, -1); line.Append(label);
                var progress = Gtk.ProgressBar.New(); progress.SetHexpand(true); progress.SetValign(Gtk.Align.Center); line.Append(progress);
                line.Append(Live(() => Percent(field.Value()), updates, "caption")); (updates ?? _updates).Add(() => progress.SetFraction(Math.Clamp((field.Value() ?? 0) / 100.0, 0, 1))); box.Append(line);
            }
            row.Append(box);
        }
        return row;
    }
}
