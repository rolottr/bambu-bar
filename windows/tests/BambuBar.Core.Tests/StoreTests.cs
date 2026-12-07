using System.Collections.Concurrent;
using BambuBar.Core.App;
using BambuBar.Core.Model;

namespace BambuBar.Core.Tests;

/// <summary>The store's rules: job history, notifications, the tray's printer, dismissed issues, settings and the
/// widgets' snapshot. Statuses are scripted; the printers are "configured" at a closed port, so nothing connects.</summary>
public sealed class StoreTests : IDisposable
{
    private sealed class Recorder : INotifier, IWidgetSink
    {
        public readonly ConcurrentQueue<(string Title, string Body, string Id)> Posts = new();
        public readonly ConcurrentQueue<(FleetSnapshot Fleet, bool Reload)> Writes = new();
        public void Post(string title, string body, string id) => Posts.Enqueue((title, body, id));
        public void RequestAuthorization() { }
        public void Write(FleetSnapshot fleet, bool reload) => Writes.Enqueue((fleet, reload));
    }

    private readonly SerialContext _context = new("StoreTests");
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "bambubar-tests-" + Guid.NewGuid());
    private readonly Recorder _recorder = new();
    private DateTimeOffset _now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    private PrinterStore? _store;

    public void Dispose()
    {
        if (_store is { } store) _context.Send(_ => store.Dispose(), null);
        _context.Dispose();
        try { Directory.Delete(_folder, true); } catch (DirectoryNotFoundException) { }
    }

    private PrinterStore Store(params string[] args) => _context.Invoke(() =>
    {
        _store = new PrinterStore(new PrinterStore.Services
        {
            Settings = new AppSettings(Path.Combine(_folder, "settings.json")),
            History = new HistoryStore(Path.Combine(_folder, "history.json")),
            Secrets = new MemorySecretStore(),
            Notifier = _recorder,
            Widgets = _recorder,
            Arguments = args,
            DiscoveryPorts = [],
            Clock = () => _now,
        });
        return _store;
    });

    private T On<T>(Func<T> f) => _context.Invoke(f);
    private void On(Action a) => _context.Send(_ => a(), null);

    private static PrinterConfig Printer(string serial, string name) =>
        // Port 1 on loopback: refused at once, so the session sits offline and only scripted statuses arrive.
        new() { Host = "127.0.0.1:1", Serial = serial, Name = name, ModelCode = "N7" };

    private static PrinterStatus Printing(int progress, string job = "Benchy", string? task = "42") => new()
    {
        State = JobState.Printing, StageId = 0, JobName = job, Progress = progress, RemainingMinutes = 100 - progress,
        Layer = progress, TotalLayers = 100, TaskId = task, Nozzle = new(220, 220),
    };

    [Fact]
    public void AJobIsRecordedAndItsEndNotified()
    {
        var store = Store();
        On(() => store.Connect(Printer("22E00A000000001", "Workshop"), "12345678"));
        var session = On(() => store.Session("22E00A000000001")!);
        On(() => session.ShowStatus(Printing(10)));   // first report: baseline, no "started"
        On(() => session.ShowStatus(Printing(50)));
        On(() => session.ShowStatus(new PrinterStatus { State = JobState.Finished, JobName = "Benchy", Progress = 100, TaskId = "42" }));

        var job = Assert.Single(On(() => store.History.ToList()));
        Assert.Equal(JobOutcome.Finished, job.Outcome);
        Assert.Equal("Benchy", job.Name);
        Assert.NotNull(job.EndedAt);
        var post = Assert.Single(_recorder.Posts);
        Assert.Equal("Print finished", post.Title);
        Assert.Equal("end.22E00A000000001", post.Id);
        Assert.StartsWith("Benchy finished in ", post.Body);
        // Saved to disk, and read back by the next run.
        Assert.Single(new HistoryStore(Path.Combine(_folder, "history.json")).Load());
    }

    [Fact]
    public void ANewPrintIsAnnouncedWhenAsked()
    {
        var store = Store();
        On(() => { store.NotifyStarted = true; store.Connect(Printer("22E00A000000001", "Workshop"), "12345678"); });
        var session = On(() => store.Session("22E00A000000001")!);
        On(() => session.ShowStatus(new PrinterStatus { State = JobState.Idle }));
        On(() => session.ShowStatus(Printing(1, "Vase", "7")));
        Assert.Contains(_recorder.Posts, p => p.Title == "Print started" && p.Body == "Vase");
    }

    [Fact]
    public void ACanceledJobIsCanceledNotFailed()
    {
        var store = Store();
        On(() => store.Connect(Printer("22E00A000000001", "Workshop"), "12345678"));
        var session = On(() => store.Session("22E00A000000001")!);
        On(() => session.ShowStatus(Printing(30)));
        // print_error 0300_400C: the printer's echo of a cancel.
        var failed = new PrinterStatus { State = JobState.Failed, JobName = "Benchy", Canceled = true };
        On(() => session.ShowStatus(failed, canceled: true));
        Assert.Equal(JobOutcome.Canceled, Assert.Single(On(() => store.History.ToList())).Outcome);
        Assert.Contains(_recorder.Posts, p => p.Title == "Print canceled");
    }

    [Fact]
    public void PausesAndNewSeriousIssuesAreNotified()
    {
        var store = Store();
        On(() => store.Connect(Printer("22E00A000000001", "Workshop"), "12345678"));
        var session = On(() => store.Session("22E00A000000001")!);
        On(() => session.ShowStatus(Printing(30)));
        var paused = Printing(30);
        paused.State = JobState.Paused;
        paused.StageId = 6;
        paused.Issues = [new PrinterIssue { Id = "HMS_0700_2300_0002_0001", Severity = IssueSeverity.Serious, Message = "Out of filament" }];
        On(() => session.ShowStatus(paused));
        Assert.Contains(_recorder.Posts, p => p.Title == "Print paused" && p.Body == "Benchy: Paused: filament ran out");
        Assert.Contains(_recorder.Posts, p => p.Title == "Workshop: Warning" && p.Body == "Out of filament");
    }

    [Fact]
    public void DismissedIssuesStayHidden()
    {
        var store = Store();
        On(() => store.Connect(Printer("22E00A000000001", "Workshop"), "12345678"));
        var session = On(() => store.Session("22E00A000000001")!);
        var issue = new PrinterIssue { Id = "0300_4006", Severity = IssueSeverity.Fatal, Message = "Clogged" };
        var report = Printing(30);
        report.Issues = [issue];
        On(() => session.ShowStatus(report));
        On(() => session.Dismiss(issue));
        Assert.Empty(On(() => session.Status!.Issues));
        On(() => session.ShowStatus(report));
        Assert.Empty(On(() => session.Status!.Issues));
    }

    [Theory]
    [InlineData("HMS_0500_0500_0001_0031", "HMS_0500_0500_0001_0031")]
    [InlineData("hms_0500_0500_0001_0031", "HMS_0500_0500_0001_0031")]
    [InlineData("0500_0500_0001_0031", "HMS_0500_0500_0001_0031")]
    [InlineData("0500-0500-0001-0031", "HMS_0500_0500_0001_0031")]
    [InlineData("HMS-0500-0500-0001-0031", "HMS_0500_0500_0001_0031")]
    [InlineData("0500 0500 0001 0031", "HMS_0500_0500_0001_0031")]
    [InlineData("HMS 0500 0500 0001 0031", "HMS_0500_0500_0001_0031")]
    [InlineData("  hms_0500_05ab_cdef_0031 \r\n", "HMS_0500_05AB_CDEF_0031")]
    [InlineData("[HMS_0500_0500_0001_0031]", "HMS_0500_0500_0001_0031")]
    [InlineData("  [hms_0500_0500_0001_0031]  ", "HMS_0500_0500_0001_0031")]
    [InlineData("[0500-0500-0001-0031]", "HMS_0500_0500_0001_0031")]
    [InlineData("HMS_0500_0500_0001_0031: Camera stream hiccup.", "HMS_0500_0500_0001_0031")]
    [InlineData("hms_0500_0500_0001_0031: Transient alert", "HMS_0500_0500_0001_0031")]
    [InlineData("[HMS_0500_0500_0001_0031]: Transient alert", "HMS_0500_0500_0001_0031")]
    [InlineData("HMS_0500_0500_0001_0031:", "HMS_0500_0500_0001_0031")]
    public void HmsCodeNormalizationAcceptsValidFormats(string input, string expected) =>
        Assert.Equal(expected, HmsCatalog.NormalizeCode(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0700_8006")]
    [InlineData("HMS_0700_8006")]
    [InlineData("0500050000010031")]
    [InlineData("HMS0500_0500_0001_0031")]
    [InlineData("HMS_0500_0500_0001")]
    [InlineData("HMS_0500_0500_0001_003")]
    [InlineData("HMS_0500_0500_0001_00310")]
    [InlineData("HMS_0500_0500_0001_0031_0000")]
    [InlineData("HMS_0500__0500_0001_0031")]
    [InlineData("HMS_0500_050G_0001_0031")]
    [InlineData("HMS_0500_0500_0001_0031; drop table")]
    [InlineData("HMS_0500_0500_0001_0031\nfoo")]
    [InlineData("[HMS_0500_0500_0001_0031")]
    [InlineData("HMS_0500_0500_0001_0031]")]
    [InlineData("[[HMS_0500_0500_0001_0031]]")]
    [InlineData("HMS_0500_0500_0001_0031:8883")]
    [InlineData("HMS_0500_0500_0001_0031: line1\nline2")]
    [InlineData("0500_0500_0001_0031: not hms prefixed")]
    [InlineData("0500_0500_0001_٠٥٠٠")]
    public void HmsCodeNormalizationRejectsInvalidFormats(string? input) =>
        Assert.Null(HmsCatalog.NormalizeCode(input));

    [Fact]
    public void IgnoreCodeWorksWithoutActiveIssueSuppressesFutureStripsActiveDeduplicatesAndUnignores()
    {
        const string serial = "22E00A000000001";
        const string code = "HMS_0500_0500_0001_0031";
        var store = Store();
        On(() => store.Connect(Printer(serial, "Workshop"), "12345678"));
        var session = On(() => store.Session(serial)!);

        // Invalid code and unknown serial are rejected without persisting.
        Assert.False(On(() => store.IgnoreCode(serial, "not-a-code")));
        Assert.False(On(() => store.IgnoreCode("UNKNOWN", code)));
        Assert.Null(On(() => session.Config.IgnoredIssues));

        // Transient alarm raises and clears before the user can click Ignore on the banner.
        var alarm = new PrinterIssue { Id = code, Severity = IssueSeverity.Serious, Message = "Transient alarm" };
        var withAlarm = Printing(30);
        withAlarm.Issues = [alarm];
        On(() => session.ShowStatus(withAlarm));
        On(() => session.ShowStatus(Printing(31)));
        Assert.Empty(On(() => session.Status!.Issues));

        // Ignoring by string works even with no active issue, normalizes input, persists, and deduplicates.
        Assert.True(On(() => store.IgnoreCode(serial, " 0500-0500-0001-0031 ")));
        Assert.Equal([code], On(() => session.Config.IgnoredIssues));
        Assert.False(On(() => store.IgnoreCode(serial, "hms_0500_0500_0001_0031")));
        Assert.Equal([code], On(() => session.Config.IgnoredIssues));

        var saved = new AppSettings(Path.Combine(_folder, "settings.json")).Get<List<PrinterConfig>>("printers")!;
        Assert.Equal([code], Assert.Single(saved).IgnoredIssues);

        // Future occurrences of the ignored code are suppressed automatically.
        On(() => session.ShowStatus(withAlarm));
        Assert.Empty(On(() => session.Status!.Issues));

        // Unignoring immediately restores the active issue from the last report.
        On(() => store.Unignore(code, serial));
        Assert.Null(On(() => session.Config.IgnoredIssues));
        Assert.Equal(code, Assert.Single(On(() => session.Status!.Issues)).Id);

        // Ignoring while active immediately strips it from Status.Issues and writes a widget snapshot.
        _recorder.Writes.Clear();
        Assert.True(On(() => store.IgnoreCode(serial, code)));
        Assert.Empty(On(() => session.Status!.Issues));
        Assert.Contains(_recorder.Writes, w => w.Reload);
    }

    [Fact]
    public void TheTrayFollowsTheBusiestPrinter()
    {
        var store = Store();
        On(() =>
        {
            store.Connect(Printer("22E00A000000001", "Idle one"), "1");
            store.Connect(Printer("22E00A000000002", "Busy one"), "2");
        });
        // Nothing busy: the selected printer (the last one connected).
        Assert.Equal("22E00A000000002", On(() => store.MenuBarSession?.Id));
        On(() => store.Select("22E00A000000001"));
        Assert.Equal("22E00A000000001", On(() => store.MenuBarSession?.Id));
        // Offline sessions don't count as busy, however they report; chosen printers always win.
        On(() => store.MenuBarSerial = "22E00A000000002");
        Assert.Equal("22E00A000000002", On(() => store.MenuBarSession?.Id));
    }

    [Fact]
    public void AutomaticTrayPrefersSoonestFinishAndUrgency()
    {
        var store = Store();
        var s1 = On(() => store.AddForTests(Printer("22E00A000000001", "Alpha")));
        var s2 = On(() => store.AddForTests(Printer("22E00A000000002", "Beta")));
        var s3 = On(() => store.AddForTests(Printer("22E00A000000003", "Gamma")));

        void Online(PrinterSession s, PrinterStatus status) => On(() =>
        {
            s.ShowPhase(new BambuBar.Core.Protocol.PrinterConnection.Phase.Online());
            s.ShowStatus(status);
        });

        // Soonest finish beats higher percentage (20% / 15m beats 90% / 60m).
        Online(s1, new PrinterStatus { State = JobState.Printing, Progress = 90, RemainingMinutes = 60, JobName = "Long" });
        Online(s2, new PrinterStatus { State = JobState.Printing, Progress = 20, RemainingMinutes = 15, JobName = "Quick" });
        Online(s3, new PrinterStatus { State = JobState.Idle });
        Assert.Equal(s2.Id, On(() => store.MenuBarSession?.Id));

        // Preparing with unknown (0m) remaining does NOT beat Printing with known remaining time.
        Online(s3, new PrinterStatus { State = JobState.Preparing, Progress = 0, RemainingMinutes = 0, JobName = "Prep" });
        Assert.Equal(s2.Id, On(() => store.MenuBarSession?.Id));

        // Printing at 99% with 0m remaining (<1m left) beats Printing with 15m left.
        Online(s1, new PrinterStatus { State = JobState.Printing, Progress = 99, RemainingMinutes = 0, JobName = "AlmostDone" });
        Assert.Equal(s1.Id, On(() => store.MenuBarSession?.Id));

        // Printing with unknown 0m (early print, <99%) beats Preparing with 0m.
        Online(s1, new PrinterStatus { State = JobState.Printing, Progress = 10, RemainingMinutes = 0, JobName = "Estimating" });
        Online(s2, new PrinterStatus { State = JobState.Finished, Progress = 100, JobName = "Done" });
        Online(s3, new PrinterStatus { State = JobState.Preparing, Progress = 0, RemainingMinutes = 0, JobName = "Prep" });
        Assert.Equal(s1.Id, On(() => store.MenuBarSession?.Id));

        // Tier 4 urgency overrides Tier 3: Paused beats Printing with 1m left.
        Online(s1, new PrinterStatus { State = JobState.Printing, Progress = 98, RemainingMinutes = 1, JobName = "OneMin" });
        Online(s2, new PrinterStatus { State = JobState.Paused, Progress = 40, RemainingMinutes = 120, JobName = "PausedJob" });
        Assert.Equal(s2.Id, On(() => store.MenuBarSession?.Id));

        // Within Tier 4: Serious issue beats plain Paused; Fatal issue beats Serious issue.
        Online(s3, new PrinterStatus
        {
            State = JobState.Printing, Progress = 50, RemainingMinutes = 90, JobName = "WarnJob",
            Issues = [new PrinterIssue { Id = "HMS_0700_2300_0002_0001", Severity = IssueSeverity.Serious, Message = "Warning" }],
        });
        Assert.Equal(s3.Id, On(() => store.MenuBarSession?.Id));
        Online(s1, new PrinterStatus
        {
            State = JobState.Printing, Progress = 50, RemainingMinutes = 95, JobName = "FatalJob",
            Issues = [new PrinterIssue { Id = "0300_4006", Severity = IssueSeverity.Fatal, Message = "Fatal" }],
        });
        Assert.Equal(s1.Id, On(() => store.MenuBarSession?.Id));

        // Tie stability: when two printing printers tie on remaining minutes, Current wins.
        Online(s1, new PrinterStatus { State = JobState.Printing, Progress = 50, RemainingMinutes = 30, JobName = "Tie1" });
        Online(s2, new PrinterStatus { State = JobState.Printing, Progress = 50, RemainingMinutes = 30, JobName = "Tie2" });
        Online(s3, new PrinterStatus { State = JobState.Idle });
        On(() => store.Select(s2.Id));
        Assert.Equal(s2.Id, On(() => store.MenuBarSession?.Id));
        On(() => store.Select(s1.Id));
        Assert.Equal(s1.Id, On(() => store.MenuBarSession?.Id));
        // When neither tied printer is Current, session order breaks the tie deterministically.
        On(() => store.Select(s3.Id));
        Assert.Equal(s1.Id, On(() => store.MenuBarSession?.Id));

        // Explicit MenuBarSerial override still wins over everything.
        On(() => store.MenuBarSerial = s3.Id);
        Assert.Equal(s3.Id, On(() => store.MenuBarSession?.Id));
    }

    [Fact]
    public void SettingsAreSavedUnderTheMacsKeys()
    {
        var store = Store();
        Assert.True(On(() => store.NotifyFinished));
        Assert.False(On(() => store.NotifyStarted));
        Assert.Equal(TrayStyle.Both, On(() => store.MenuBarStyle));
        On(() => { store.MenuBarStyle = TrayStyle.Percent; store.NotifyStarted = true; store.Connect(Printer("22e00a000000001", "Lower"), "1"); });
        var saved = new AppSettings(Path.Combine(_folder, "settings.json"));
        Assert.Equal("percent", saved.Get<string>("menuBarStyle"));
        Assert.True(saved.Get("notifyStarted", false));
        Assert.Equal("22e00a000000001", Assert.Single(saved.Get<List<PrinterConfig>>("printers")!).Serial);
    }

    /// <summary>Item #112: each printer's first connection phase wrote the widgets' snapshot before the next printer was
    /// added, so the first write listed one printer. A widget set to the other showed another printer (Linux cards)
    /// or lost its state file as stale (Windows). The launch now writes once, with every printer.</summary>
    [Fact]
    public void TheLaunchWritesTheWidgetsOnceWithEveryPrinter()
    {
        new AppSettings(Path.Combine(_folder, "settings.json")).Set(AppSettings.Keys.Printers,
            new List<PrinterConfig> { Printer("22E00A000000001", "P2S"), Printer("20P00A000000002", "X2D") });
        var store = Store();
        var writes = On(() =>
        {
            store.Secrets.SetAccessCode("12345678", "22E00A000000001");
            store.Secrets.SetAccessCode("12345678", "20P00A000000002");
            store.Start();
            // Read on the store's context, before the refused connections report back.
            return _recorder.Writes.ToList();
        });
        var write = Assert.Single(writes);
        Assert.Equal(["22E00A000000001", "20P00A000000002"], write.Fleet.Printers.Select(p => p.Serial));
    }

    /// <summary>Item #112: a widget with a printer chosen shows that printer and no other.</summary>
    [Fact]
    public void AWidgetsChosenPrinterIsNeverAnother()
    {
        PrinterSnapshot Snap(string serial, string name) => new()
        {
            Serial = serial, PrinterName = name, Model = name, Link = PrinterSnapshot.LinkState.Online, SavedAt = DateTimeOffset.Now,
        };
        var onlyP2S = new FleetSnapshot { Printers = [Snap("22E00A000000001", "P2S")], MenuBarSerial = "22E00A000000001", SavedAt = DateTimeOffset.Now };
        var missing = onlyP2S.For("20P00A000000002");
        Assert.Equal("20P00A000000002", missing.Serial);
        Assert.Equal("X2D", missing.PrinterName);
        Assert.Equal(PrinterSnapshot.LinkState.Offline, missing.Link);
        Assert.Null(missing.Status);

        var both = onlyP2S with { Printers = [Snap("22E00A000000001", "P2S"), Snap("20P00A000000002", "X2D")] };
        Assert.Equal("20P00A000000002", both.For("20p00a000000002").Serial);
        Assert.Equal(PrinterSnapshot.LinkState.Online, both.For("20p00a000000002").Link);
        // No printer chosen: the tray's, else the first (unchanged).
        Assert.Equal("22E00A000000001", both.For(null).Serial);
        Assert.Equal("20P00A000000002", (both with { MenuBarSerial = "20P00A000000002" }).For(null).Serial);
        Assert.Equal(PrinterSnapshot.LinkState.Unconfigured, (both with { Printers = [] }).For(null).Link);
    }

    [Fact]
    public void RenamingAndForgetting()
    {
        var store = Store();
        On(() => store.Connect(Printer("22E00A000000001", "Workshop"), "1"));
        On(() => store.Rename("22E00A000000001", "  "));
        Assert.Equal("22E00A000000001", On(() => store.Session("22E00A000000001")!.Config.Name));
        On(() => store.Forget("22E00A000000001"));
        Assert.False(On(() => store.IsConfigured));
        Assert.Empty(new AppSettings(Path.Combine(_folder, "settings.json")).Get<List<PrinterConfig>>("printers")!);
    }

    [Fact]
    public void WidgetsGetAReloadWhenTheStateChanges()
    {
        var store = Store();
        On(() => store.Connect(Printer("22E00A000000001", "Workshop"), "1"));
        var session = On(() => store.Session("22E00A000000001")!);
        _recorder.Writes.Clear();
        On(() => session.ShowStatus(Printing(10)));
        Assert.Contains(_recorder.Writes, w => w.Reload);
        _recorder.Writes.Clear();
        // One percent more is the same five-percent bucket: no redraw needed.
        On(() => session.ShowStatus(Printing(11)));
        Assert.DoesNotContain(_recorder.Writes, w => w.Reload);
        var last = _recorder.Writes.LastOrDefault().Fleet ?? On(() => store.Fleet);
        Assert.Equal("Workshop", Assert.Single(last.Printers).PrinterName);
    }

    [Fact]
    public void RefreshWidgetsForcesSnapshotAndReloadEvenWhenStateUnchanged()
    {
        var store = Store();
        On(() => store.Connect(Printer("22E00A000000001", "Workshop"), "1"));
        var session = On(() => store.Session("22E00A000000001")!);
        On(() =>
        {
            session.ShowStatus(Printing(40));
            _recorder.Writes.Clear();
            store.RefreshWidgets();
        });
        var reloaded = Assert.Single(_recorder.Writes, w => w.Reload);
        Assert.Equal("Workshop", Assert.Single(reloaded.Fleet.Printers).PrinterName);
    }

    [Fact]
    public void DemoFleetRunsWithoutSavingAnything()
    {
        var store = Store("--demo", "printing", "--fleet");
        On(store.Start);
        Assert.True(On(() => store.IsDemo));
        Assert.Equal(6, On(() => store.Sessions.Count));
        Assert.All(On(() => store.Sessions.ToList()), s => Assert.True(s.IsDemo));
        Assert.Equal("Rear Dry Pod", On(() => store.Current!.Status!.JobName));
        Assert.Equal("P2S Workshop", On(() => store.Current!.Config.Name));
        Assert.Empty(_recorder.Writes);
        Assert.False(File.Exists(Path.Combine(_folder, "settings.json")));
        Assert.NotEmpty(On(() => store.History.ToList()));
    }

    [Fact]
    public void HistoryKeepsFivePerPrinter()
    {
        var path = Path.Combine(_folder, "h.json");
        var history = new HistoryStore(path);
        var jobs = Enumerable.Range(0, 8).Select(i => new JobRecord
        {
            Name = $"Job {i}", StartedAt = DateTimeOffset.Now, Outcome = JobOutcome.Finished, PrinterSerial = i % 2 == 0 ? "A" : "B",
        });
        history.Save(jobs);
        var loaded = history.Load();
        Assert.Equal(8, loaded.Count);
        history.Save([.. loaded, .. loaded]);
        Assert.Equal(10, history.Load().Count);
    }

    [Theory]
    [InlineData(TrayStyle.Both, JobState.Printing, 64, 62, "64% · 1h 02m")]
    [InlineData(TrayStyle.Both, JobState.Paused, 64, 62, "64% · Paused")]
    [InlineData(TrayStyle.Both, JobState.Preparing, 0, 160, "Preparing")]
    [InlineData(TrayStyle.Remaining, JobState.Printing, 64, 0, "64%")]
    [InlineData(TrayStyle.Percent, JobState.Printing, 64, 62, "64%")]
    [InlineData(TrayStyle.Icon, JobState.Printing, 64, 62, null)]
    public void TrayText(TrayStyle style, JobState state, int progress, int minutes, string? expected) =>
        Assert.Equal(expected, style.Text(new PrinterStatus { State = state, Progress = progress, RemainingMinutes = minutes }));

    [Theory]
    [InlineData(0, "<1m")]
    [InlineData(45, "45m")]
    [InlineData(125, "2h 05m")]
    [InlineData(1500, "1d 1h")]
    public void Durations(int minutes, string expected) => Assert.Equal(expected, Format.Duration(minutes));

    [Fact]
    public void NaturalOrder() =>
        Assert.Equal(["P2S 2", "p2s 10", "X1C"], new[] { "X1C", "p2s 10", "P2S 2" }.Order(NaturalComparer.Instance));

    [Fact]
    public void FlickeringHmsIssueNotifiesOnceWithinSixHoursWhileActivityRecordsEveryFlash()
    {
        const string serial = "039F00000000008";
        const string code = "HMS_0500_0500_0001_0031";
        var store = Store();
        On(() => store.Connect(new PrinterConfig { Host = "127.0.0.1:1", Serial = serial, Name = "A1 Desk", ModelCode = "N2S" }, "12345678"));
        var session = On(() => store.Session(serial)!);

        var clear = new PrinterStatus { State = JobState.Finished, JobName = "Desk Organizer", Progress = 100 };
        var flicker = new PrinterStatus
        {
            State = JobState.Finished,
            JobName = "Desk Organizer",
            Progress = 100,
            Issues = [new PrinterIssue { Id = code, Severity = IssueSeverity.Fatal, Message = "Studio / Suite is not compatible with this device." }],
        };

        // Baseline without issue.
        On(() => session.ShowStatus(clear));
        Assert.Empty(_recorder.Posts);

        // Flash 1 at t=0 -> notifies once, shows active banner, logs to Activity.
        On(() => session.ShowStatus(flicker));
        Assert.Single(On(() => session.Status!.Issues));
        Assert.Single(_recorder.Posts);

        // Clears after 2s, flashes again at 20s and 40s -> throttled within 6h, but Activity and banner still record every flash.
        for (var i = 0; i < 3; i++)
        {
            _now = _now.AddSeconds(2);
            On(() => session.ShowStatus(clear));
            Assert.Empty(On(() => session.Status!.Issues));

            _now = _now.AddSeconds(18);
            On(() => session.ShowStatus(flicker));
            Assert.Single(On(() => session.Status!.Issues));
        }

        // Still only 1 OS notification total despite 4 flashes.
        Assert.Single(_recorder.Posts);
        var issueEntries = On(() => store.Activity.Entries.Where(e => e.Category == ActivityLog.Category.Issue).ToList());
        Assert.Equal(4, issueEntries.Count(e => e.Summary.StartsWith($"{code}:", StringComparison.Ordinal)));
        Assert.Equal(3, issueEntries.Count(e => e.Summary == $"Cleared {code}"));

        // Clear flash 4 after 2s (transient, < 60s), then advance to 5h 59m 59s -> still throttled.
        _now = _now.AddSeconds(2);
        On(() => session.ShowStatus(clear));
        _now = new DateTimeOffset(2026, 12, 5, 17, 59, 59, TimeSpan.Zero);
        On(() => session.ShowStatus(flicker));
        Assert.Single(_recorder.Posts);

        // Clear and re-raise at exactly 6h 00m 00s after flash 1 -> recurring unignored issue may notify once again.
        _now = new DateTimeOffset(2026, 12, 5, 18, 0, 0, TimeSpan.Zero);
        On(() => session.ShowStatus(clear));
        On(() => session.ShowStatus(flicker));
        Assert.Equal(2, _recorder.Posts.Count);
    }

    [Fact]
    public void CooledDownFlickerNeverShadowsNewRealFaultAndScopesByPrinterAndCode()
    {
        const string a1Serial = "039F00000000008";
        const string p2sSerial = "22E00A000000001";
        const string flickerCode = "HMS_0500_0500_0001_0031";
        const string filamentCode = "HMS_0700_2300_0002_0001";
        var store = Store();
        On(() =>
        {
            store.Connect(new PrinterConfig { Host = "127.0.0.1:1", Serial = a1Serial, Name = "A1 Desk", ModelCode = "N2S" }, "1");
            store.Connect(new PrinterConfig { Host = "127.0.0.1:1", Serial = p2sSerial, Name = "P2S Shop", ModelCode = "N7" }, "2");
        });
        var a1 = On(() => store.Session(a1Serial)!);
        var p2s = On(() => store.Session(p2sSerial)!);

        var flickerIssue = new PrinterIssue { Id = flickerCode, Severity = IssueSeverity.Fatal, Message = "Incompatible Studio" };
        var filamentIssue = new PrinterIssue { Id = filamentCode, Severity = IssueSeverity.Serious, Message = "Out of filament" };

        On(() => a1.ShowStatus(Printing(10)));
        On(() => p2s.ShowStatus(Printing(10)));

        // Flash 1 on A1 puts HMS_0500_0500_0001_0031 on cooldown for A1.
        var a1Flicker = Printing(11);
        a1Flicker.Issues = [flickerIssue];
        On(() => a1.ShowStatus(a1Flicker));
        Assert.Single(_recorder.Posts);

        // Clear on A1.
        _now = _now.AddSeconds(2);
        On(() => a1.ShowStatus(Printing(12)));

        // Both the cooled-down fatal flicker AND a brand-new serious filament fault arrive in the same report.
        // Cooled-down issue is first by severity, so it MUST be filtered out before picking first.
        _now = _now.AddSeconds(18);
        var combined = Printing(13);
        combined.Issues = [flickerIssue, filamentIssue];
        On(() => a1.ShowStatus(combined));
        Assert.Equal(2, _recorder.Posts.Count);
        Assert.Contains(_recorder.Posts, p => p.Id == $"{filamentCode}.{a1Serial}");

        // Same flickering code on a different printer (P2S) notifies immediately.
        var p2sFlicker = Printing(11);
        p2sFlicker.Issues = [flickerIssue];
        On(() => p2s.ShowStatus(p2sFlicker));
        Assert.Equal(3, _recorder.Posts.Count);
        Assert.Contains(_recorder.Posts, p => p.Id == $"{flickerCode}.{p2sSerial}");
    }

    [Fact]
    public void CooldownClearsOnUnignoreAndForgetAndNeverStampsWhenNotificationsDisabled()
    {
        const string serial = "039F00000000008";
        const string code = "HMS_0500_0500_0001_0031";
        var store = Store();
        On(() =>
        {
            store.NotifyFailed = false;
            store.NotifyPaused = false;
            store.Connect(new PrinterConfig { Host = "127.0.0.1:1", Serial = serial, Name = "A1 Desk", ModelCode = "N2S" }, "1");
        });
        var session = On(() => store.Session(serial)!);
        var issue = new PrinterIssue { Id = code, Severity = IssueSeverity.Fatal, Message = "Incompatible Studio" };
        var withIssue = Printing(20);
        withIssue.Issues = [issue];

        // Notifications disabled: flash does not post and does NOT stamp cooldown.
        On(() => session.ShowStatus(Printing(19)));
        On(() => session.ShowStatus(withIssue));
        Assert.Empty(_recorder.Posts);
        On(() => session.ShowStatus(Printing(21)));

        // Re-enable notifications: next flash notifies right away.
        On(() => store.NotifyFailed = true);
        _now = _now.AddSeconds(20);
        On(() => session.ShowStatus(withIssue));
        Assert.Single(_recorder.Posts);
        On(() => session.ShowStatus(Printing(22)));

        // Ignore then Unignore (even via alternate format) clears the cooldown so next flash notifies immediately.
        Assert.True(On(() => store.IgnoreCode(serial, code)));
        On(() => store.Unignore("0500-0500-0001-0031", serial));
        _now = _now.AddSeconds(20);
        On(() => session.ShowStatus(withIssue));
        Assert.Equal(2, _recorder.Posts.Count);
        On(() => session.ShowStatus(Printing(23)));

        // Forget clears all cooldown entries for that printer; re-adding it allows immediate notification.
        On(() => store.Forget(serial));
        On(() => store.Connect(new PrinterConfig { Host = "127.0.0.1:1", Serial = serial, Name = "A1 Desk", ModelCode = "N2S" }, "1"));
        session = On(() => store.Session(serial)!);
        On(() => session.ShowStatus(Printing(24)));
        _now = _now.AddSeconds(20);
        On(() => session.ShowStatus(withIssue));
        Assert.Equal(3, _recorder.Posts.Count);
    }

    [Fact]
    public void SustainedFaultResetClearsCooldownAtSixtySecondsWhileTransientFlickerStaysMuted()
    {
        const string serial = "22E00A000000001";
        const string filamentCode = "HMS_0700_2300_0002_0001";
        const string flickerCode = "HMS_0500_0500_0001_0031";
        var store = Store();
        On(() => store.Connect(Printer(serial, "Workshop"), "12345678"));
        var session = On(() => store.Session(serial)!);

        var filament = new PrinterIssue { Id = filamentCode, Severity = IssueSeverity.Serious, Message = "Out of filament" };
        var flicker = new PrinterIssue { Id = flickerCode, Severity = IssueSeverity.Fatal, Message = "Incompatible Studio" };

        PrinterStatus WithIssue(PrinterIssue issue)
        {
            var status = Printing(40);
            status.Issues = [issue];
            return status;
        }

        // Baseline.
        On(() => session.ShowStatus(Printing(39)));

        // 1. Transient flicker: raised at t=0, cleared after 2s (< 60s), re-raised 30s later -> suppressed (1 post).
        On(() => session.ShowStatus(WithIssue(flicker)));
        Assert.Single(_recorder.Posts);
        _now = _now.AddSeconds(2);
        On(() => session.ShowStatus(Printing(41)));
        _now = _now.AddSeconds(30);
        On(() => session.ShowStatus(WithIssue(flicker)));
        Assert.Single(_recorder.Posts);
        _now = _now.AddSeconds(2);
        On(() => session.ShowStatus(Printing(42)));

        // 2. Sustained fault (filament runout): raised, stays active for 90s (>= 60s), cleared, then recurs 10m later -> notifies again!
        On(() => session.ShowStatus(WithIssue(filament)));
        Assert.Equal(2, _recorder.Posts.Count);
        _now = _now.AddSeconds(30);
        On(() => session.ShowStatus(WithIssue(filament))); // still active; must not reset raisedAt
        _now = _now.AddSeconds(60); // total active = 90s
        On(() => session.ShowStatus(Printing(43)));
        _now = _now.AddMinutes(10);
        On(() => session.ShowStatus(WithIssue(filament)));
        Assert.Equal(3, _recorder.Posts.Count);

        // 3. Exact 60-second boundary: clear at 59s keeps cooldown armed; clear at exactly 60s resets cooldown.
        var boundaryIssue = new PrinterIssue { Id = "HMS_0300_0100_0001_0001", Severity = IssueSeverity.Serious, Message = "Boundary fault" };
        On(() => session.ShowStatus(Printing(44)));
        On(() => session.ShowStatus(WithIssue(boundaryIssue)));
        Assert.Equal(4, _recorder.Posts.Count);

        // Cleared after 59s -> still transient -> re-raise 10s later is suppressed.
        _now = _now.AddSeconds(59);
        On(() => session.ShowStatus(Printing(45)));
        _now = _now.AddSeconds(10);
        On(() => session.ShowStatus(WithIssue(boundaryIssue)));
        Assert.Equal(4, _recorder.Posts.Count);

        // Keep that second occurrence active for exactly 60s before clearing -> cooldown resets -> re-raise notifies!
        _now = _now.AddSeconds(60);
        On(() => session.ShowStatus(Printing(46)));
        _now = _now.AddSeconds(10);
        On(() => session.ShowStatus(WithIssue(boundaryIssue)));
        Assert.Equal(5, _recorder.Posts.Count);
    }
}

public sealed class DemoConnectionScenes : IDisposable
{
    private readonly SerialContext _context = new("DemoConnectionScenes");
    public void Dispose() => _context.Dispose();

    [Theory]
    [InlineData("connecting", typeof(BambuBar.Core.Protocol.PrinterConnection.Phase.Connecting))]
    [InlineData("unauthorized", typeof(BambuBar.Core.Protocol.PrinterConnection.Phase.Unauthorized))]
    [InlineData("certificate", typeof(BambuBar.Core.Protocol.PrinterConnection.Phase.Certificate))]
    public void ConnectionCardsHaveDemoScenes(string scene, Type phase)
    {
        var store = _context.Invoke(() => new PrinterStore(new PrinterStore.Services
        {
            Settings = new AppSettings(null), History = new HistoryStore(null), Secrets = new MemorySecretStore(),
            Arguments = ["--demo", scene], DiscoveryPorts = [],
        }));
        _context.Send(_ => store.Start(), null);
        Assert.IsType(phase, _context.Invoke(() => store.Current!.Phase));
        Assert.Null(_context.Invoke(() => store.Current!.Status));
        _context.Send(_ => store.Dispose(), null);
    }
}
