using BambuBar.Core.App;
using BambuBar.Core.Model;
using BambuBar.Core.Protocol;

namespace BambuBar.Core.Tests;

/// <summary>Multi-printer tray tooltip formatting, fleet ordering, 127-character Win32 bounds, and stale-finished
/// aging (both via persisted job history and in-session fallback).</summary>
public sealed class TraySummaryTests : IDisposable
{
    private readonly SerialContext _context = new("TraySummaryTests");
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "bambubar-tray-tests-" + Guid.NewGuid());
    private DateTimeOffset _now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private PrinterStore? _store;

    public void Dispose()
    {
        if (_store is { } store) _context.Send(_ => store.Dispose(), null);
        _context.Dispose();
        try { Directory.Delete(_folder, true); } catch (DirectoryNotFoundException) { }
    }

    private PrinterStore Store() => _context.Invoke(() =>
    {
        _store = new PrinterStore(new PrinterStore.Services
        {
            Settings = new AppSettings(null),
            History = new HistoryStore(null),
            Secrets = new MemorySecretStore(),
            DiscoveryPorts = [],
            Clock = () => _now,
        });
        return _store;
    });

    private T On<T>(Func<T> f) => _context.Invoke(f);
    private void On(Action a) => _context.Send(_ => a(), null);

    private PrinterSession AddOnline(PrinterStore store, string serial, string name, PrinterStatus status) => On(() =>
    {
        var session = store.AddForTests(new PrinterConfig { Host = "127.0.0.1:1", Serial = serial, Name = name, ModelCode = "N7" });
        session.ShowPhase(new PrinterConnection.Phase.Online());
        session.ShowStatus(status);
        return session;
    });

    private PrinterSession AddOffline(PrinterStore store, string serial, string name) => On(() =>
    {
        var session = store.AddForTests(new PrinterConfig { Host = "127.0.0.1:1", Serial = serial, Name = name, ModelCode = "N7" });
        session.ShowPhase(new PrinterConnection.Phase.Offline("Unreachable"));
        return session;
    });

    [Fact]
    public void ZeroAndSinglePrinterPreserveClassicFormat()
    {
        var store = Store();
        Assert.Equal("Bambu Bar · No printer set up", On(() => TraySummary.WindowsText(store)));

        var end = _now.AddMinutes(76);
        AddOnline(store, "S1", "H2C", new PrinterStatus
        {
            State = JobState.Printing, Progress = 28, RemainingMinutes = 76, UpdatedAt = _now, JobName = "Bracket",
        });
        var single = On(() => TraySummary.WindowsText(store));
        Assert.StartsWith("Bambu Bar\nH2C · 28% · 1h 16m · Done ", single);
        Assert.Contains(Format.Finish(end), single);
        Assert.True(single.Length <= TraySummary.WindowsMaxLength);
    }

    [Fact]
    public void MultiPrinterSortsByUrgencySoonestFinishAndNaturalName()
    {
        var store = Store();
        AddOffline(store, "S6", "Zeta Offline");
        AddOnline(store, "S5", "Idle B", new PrinterStatus { State = JobState.Idle });
        AddOnline(store, "S4", "Idle A", new PrinterStatus { State = JobState.Idle });
        AddOnline(store, "S3", "Fresh Done", new PrinterStatus { State = JobState.Finished, Progress = 100, JobName = "Part" });
        AddOnline(store, "S2", "Long Print", new PrinterStatus { State = JobState.Printing, Progress = 85, RemainingMinutes = 120, JobName = "Big" });
        AddOnline(store, "S1", "Fast Print", new PrinterStatus { State = JobState.Printing, Progress = 25, RemainingMinutes = 18, JobName = "Small" });
        AddOnline(store, "S0", "Paused One", new PrinterStatus { State = JobState.Paused, Progress = 40, RemainingMinutes = 50, JobName = "Stuck" });

        var order = On(() => TraySummary.FleetOrder(store).Select(s => s.Config.Name).ToList());
        Assert.Equal(["Paused One", "Fast Print", "Long Print", "Fresh Done", "Idle A", "Idle B", "Zeta Offline"], order);
    }

    [Fact]
    public void TwoAndFourPrintersRenderAllLinesUnderWindowsLimit()
    {
        var store = Store();
        AddOnline(store, "S1", "H2C", new PrinterStatus { State = JobState.Printing, Progress = 28, RemainingMinutes = 76 });
        AddOnline(store, "S2", "H2D", new PrinterStatus { State = JobState.Idle });

        var two = On(() => TraySummary.WindowsText(store));
        Assert.Equal("Bambu Bar\nH2C · 28% · 1h 16m\nH2D · Ready", two);
        Assert.True(two.Length <= TraySummary.WindowsMaxLength);

        AddOnline(store, "S3", "A1", new PrinterStatus { State = JobState.Paused, Progress = 55, RemainingMinutes = 30 });
        AddOnline(store, "S4", "P1S", new PrinterStatus { State = JobState.Finished, Progress = 100 });

        var four = On(() => TraySummary.WindowsText(store));
        Assert.Equal("Bambu Bar\nA1 · Paused · 55%\nH2C · 28% · 1h 16m\nP1S · Finished\nH2D · Ready", four);
        Assert.True(four.Length <= TraySummary.WindowsMaxLength);
    }

    [Fact]
    public void OverflowCollapsesTrailingReadyPrintersOrAppendsPlusMoreStrictlyWithin127Chars()
    {
        // Case 1: 3 busy printers + 3 idle printers -> collapses trailing idle printers into "3 ready".
        var store = Store();
        AddOnline(store, "B1", "P2S Workshop", new PrinterStatus { State = JobState.Printing, Progress = 64, RemainingMinutes = 62 });
        AddOnline(store, "B2", "H2D Studio", new PrinterStatus { State = JobState.Printing, Progress = 22, RemainingMinutes = 135 });
        AddOnline(store, "B3", "A1 Desk", new PrinterStatus { State = JobState.Paused, Progress = 45, RemainingMinutes = 40 });
        AddOnline(store, "I1", "X1C Garage", new PrinterStatus { State = JobState.Idle });
        AddOnline(store, "I2", "P1S Office", new PrinterStatus { State = JobState.Idle });
        AddOnline(store, "I3", "A1 mini Shelf", new PrinterStatus { State = JobState.Idle });

        var collapsed = On(() => TraySummary.WindowsText(store));
        Assert.True(collapsed.Length <= TraySummary.WindowsMaxLength, $"Length {collapsed.Length}: {collapsed}");
        Assert.EndsWith("\n3 ready", collapsed);
        Assert.Contains("A1 Desk · Paused · 45%", collapsed);
        Assert.Contains("P2S Workshop · 64% · 1h 02m", collapsed);
        Assert.Contains("H2D Studio · 22% · 2h 15m", collapsed);

        // Case 2: 8 active printers -> clean line-boundary "+N more" strictly <= 127 chars.
        var bigStore = Store();
        for (var i = 1; i <= 8; i++)
        {
            AddOnline(bigStore, $"P{i}", $"Workshop Printer {i}", new PrinterStatus
            {
                State = JobState.Printing, Progress = i * 10, RemainingMinutes = i * 15,
            });
        }
        var eight = On(() => TraySummary.WindowsText(bigStore));
        Assert.True(eight.Length <= TraySummary.WindowsMaxLength, $"Length {eight.Length}: {eight}");
        var lines = eight.Split('\n');
        Assert.Equal("Bambu Bar", lines[0]);
        Assert.StartsWith("+", lines[^1]);
        Assert.EndsWith(" more", lines[^1]);
        // Every printer line shown is complete (never truncated mid-status).
        foreach (var line in lines[1..^1]) Assert.Contains("%", line);

        // Linux tooltip has no 127-char truncation and lists all 8 printers.
        var linux = On(() => TraySummary.LinuxTooltip(bigStore));
        Assert.Equal(8, linux.Split('\n').Length);
    }

    [Fact]
    public void VeryLongPrinterNamesNeverExceed127CharsAndKeepStatus()
    {
        var store = Store();
        var hugeName = new string('W', 140);
        AddOnline(store, "L1", hugeName, new PrinterStatus { State = JobState.Printing, Progress = 50, RemainingMinutes = 25 });
        var single = On(() => TraySummary.WindowsText(store));
        Assert.True(single.Length <= TraySummary.WindowsMaxLength);

        AddOnline(store, "L2", "Short", new PrinterStatus { State = JobState.Idle });
        var multi = On(() => TraySummary.WindowsText(store));
        Assert.True(multi.Length <= TraySummary.WindowsMaxLength, $"Length {multi.Length}: {multi}");
        Assert.Contains("50% · 25m", multi);
        Assert.EndsWith("\n1 ready", multi);
    }

    [Fact]
    public void FinishedPrintersAgeIntoReadyViaHistoryWithoutMutatingRawState()
    {
        var store = Store();
        var active = AddOnline(store, "S1", "H2C", new PrinterStatus { State = JobState.Printing, Progress = 30, RemainingMinutes = 60, JobName = "Active", TaskId = "1" });
        var done = AddOnline(store, "S2", "H2D", new PrinterStatus { State = JobState.Printing, Progress = 95, RemainingMinutes = 2, JobName = "OldJob", TaskId = "99" });
        var idle = AddOnline(store, "S3", "A1", new PrinterStatus { State = JobState.Idle });

        // Complete the print on H2D so TrackJob records JobRecord.EndedAt = _now.
        On(() => done.ShowStatus(new PrinterStatus { State = JobState.Finished, Progress = 100, JobName = "OldJob", TaskId = "99" }));

        // Immediately after finishing (< 4h): shown as Finished and sorted above Idle.
        Assert.False(On(() => TraySummary.IsStaleFinished(store, done)));
        Assert.True(On(() => TraySummary.HasFreshFinished(store)));
        Assert.Equal(["H2C", "H2D", "A1"], On(() => TraySummary.FleetOrder(store).Select(s => s.Config.Name).ToList()));
        Assert.Contains("H2D · Finished", On(() => TraySummary.WindowsText(store)));

        // Advance clock by 4 hours: H2D ages into Ready for tray & fleet order, sorting alphabetically with A1.
        _now = _now.AddHours(4);
        Assert.True(On(() => TraySummary.IsStaleFinished(store, done)));
        Assert.False(On(() => TraySummary.HasFreshFinished(store)));
        Assert.Equal(["H2C", "A1", "H2D"], On(() => TraySummary.FleetOrder(store).Select(s => s.Config.Name).ToList()));
        Assert.Contains("H2D · Ready", On(() => TraySummary.WindowsText(store)));

        // Raw PrinterStatus.State is NEVER mutated.
        Assert.Equal(JobState.Finished, On(() => done.Status!.State));
        _ = active;
        _ = idle;
    }

    [Fact]
    public void FinishedPrintersAgeIntoReadyViaFinishedSinceFallbackWhenHistoryHasNoRecord()
    {
        var store = Store();
        // App started after the print already finished: no JobRecord in history, only FinishedSince.
        var done = AddOnline(store, "S1", "H2D", new PrinterStatus { State = JobState.Finished, Progress = 100, JobName = "EarlierPrint", TaskId = "77" });

        Assert.Empty(On(() => store.HistoryFor(done.Id)));
        Assert.Equal(_now, On(() => done.FinishedSince));
        Assert.False(On(() => TraySummary.IsStaleFinished(store, done)));
        Assert.Equal("Bambu Bar\nH2D · Finished", On(() => TraySummary.WindowsText(store)));

        // Still fresh at 3h 59m.
        _now = _now.AddHours(3).AddMinutes(59);
        Assert.False(On(() => TraySummary.IsStaleFinished(store, done)));
        Assert.True(On(() => TraySummary.HasFreshFinished(store)));

        // Aged at 4h 00m.
        _now = _now.AddMinutes(1);
        Assert.True(On(() => TraySummary.IsStaleFinished(store, done)));
        Assert.False(On(() => TraySummary.HasFreshFinished(store)));
        Assert.Equal("Bambu Bar\nH2D · Ready", On(() => TraySummary.WindowsText(store)));
        Assert.Equal(JobState.Finished, On(() => done.Status!.State));
    }

    private static void AssertValidUtf16(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]))
            {
                Assert.True(i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]),
                    $"Unpaired high surrogate at index {i} in '{text}'");
                i++;
            }
            else
            {
                Assert.False(char.IsLowSurrogate(text[i]),
                    $"Unpaired low surrogate at index {i} in '{text}'");
            }
        }
    }

    [Fact]
    public void TruncatingEmojiSurrogatePairsAtExactBoundaryNeverLeavesLoneSurrogates()
    {
        // 1. Clamp boundary: "Bambu Bar\n" (10 chars) + 115 'A's + "🚀" (indices 125..126) + " · Ready" (8 chars) -> 135 chars.
        //    maxLength = 127 -> cut at 126 lands right between high surrogate (125) and low surrogate (126).
        var singleStore = Store();
        var singleName = new string('A', 115) + "🚀";
        AddOnline(singleStore, "E1", singleName, new PrinterStatus { State = JobState.Idle });
        var single = On(() => TraySummary.WindowsText(singleStore));
        Assert.True(single.Length <= TraySummary.WindowsMaxLength, $"Length {single.Length}");
        AssertValidUtf16(single);
        Assert.EndsWith("A…", single);

        // 2. CompactLine name-shortening boundary in multi-printer tooltip:
        //    header "Bambu Bar" (9) + "\n" (1) + line0 (budget) + "\n" (1) + "1 ready" (7) = 127 -> budget = 109.
        //    suffix = " · 50% · 25m" (12 chars) -> nameBudget = 97 -> nameBudget - 1 = 96.
        //    Place "🚀" at indices 95..96 so cut at 96 lands on the high surrogate!
        var multiStore = Store();
        var boundaryName = new string('B', 95) + "🚀" + new string('Z', 30);
        AddOnline(multiStore, "M1", boundaryName, new PrinterStatus { State = JobState.Printing, Progress = 50, RemainingMinutes = 25 });
        AddOnline(multiStore, "M2", "IdleOne", new PrinterStatus { State = JobState.Idle });
        var multi = On(() => TraySummary.WindowsText(multiStore));
        Assert.True(multi.Length <= TraySummary.WindowsMaxLength, $"Length {multi.Length}");
        AssertValidUtf16(multi);
        Assert.Contains("B… · 50% · 25m", multi);
        Assert.EndsWith("\n1 ready", multi);

        // 3. Name starting with an emoji when nameBudget == 2 (1 code unit before ellipsis) and limit == 1.
        var emojiStart = AddOnline(multiStore, "M3", "🚀Printer", new PrinterStatus { State = JobState.Idle });
        // suffix = " · Ready" (8 chars); limit = 10 -> nameBudget = 2 -> nameBudget - 1 = 1 (high surrogate at index 0!).
        var tight = On(() => TraySummary.CompactLine(emojiStart, staleFinished: false, maxLength: 10));
        Assert.True(tight.Length <= 10, $"Length {tight.Length}");
        AssertValidUtf16(tight);
        var tiny = On(() => TraySummary.CompactLine(emojiStart, staleFinished: false, maxLength: 1));
        Assert.True(tiny.Length <= 1);
        AssertValidUtf16(tiny);
        Assert.Equal("", tiny);
        Assert.Equal("", TraySummary.SafePrefix("🚀", 1));
        Assert.Equal("🚀", TraySummary.SafePrefix("🚀", 2));
    }
}
