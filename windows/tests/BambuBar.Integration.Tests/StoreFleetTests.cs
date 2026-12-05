using System.Collections.Concurrent;
using BambuBar.Core;
using BambuBar.Core.App;
using BambuBar.Core.Model;
using BambuBar.Core.Protocol;

namespace BambuBar.Integration.Tests;

/// <summary>The store against the mock fleet, as <c>BambuBar.exe --emulator &lt;conf&gt; --add-all</c> runs it: every
/// printer is imported from the settings file, added with its stale code first, falls back to the working one, and
/// comes online. Nothing is saved.</summary>
[Collection(nameof(Simulators))]
public class StoreFleetTests
{
    private sealed class RecordingNotifier : INotifier
    {
        public readonly ConcurrentQueue<(string Title, string Body, string Id)> Posts = new();
        public void Post(string title, string body, string id) => Posts.Enqueue((title, body, id));
        public void RequestAuthorization() { }
    }

    [Fact]
    public async Task AddAllBringsTheWholeFleetOnline()
    {
        Simulators.Require();
        using var context = new SerialContext("StoreFleetTests");
        var store = context.Invoke(() => new PrinterStore(new PrinterStore.Services
        {
            Settings = new AppSettings(null),
            History = new HistoryStore(null),
            Secrets = new MemorySecretStore(),
            Arguments = ["--emulator", Simulators.FleetSettings, "--add-all"],
            DiscoveryPorts = [Simulators.AnnouncementPort],
        }));
        try
        {
            context.Send(_ => store.Start(), null);
            var online = 0;
            for (var i = 0; i < 60; i++)
            {
                await Task.Delay(500, TestContext.Current.CancellationToken);
                online = context.Invoke(() => store.Sessions.Count(s => s.Phase is PrinterConnection.Phase.Online && s.Status is not null));
                if (online == Simulators.FleetSize - 1) break;
            }
            Assert.Equal(Simulators.FleetSize - 1, online);
            Assert.Equal(Simulators.FleetSize, context.Invoke(() => store.Sessions.Count));
            Assert.True(context.Invoke(() => store.IsDemo));
            // Named from their announcements, not placeholders.
            Assert.All(context.Invoke(() => store.Sessions.Where(s => s.Id != Simulators.SwitchedOffPrinter).ToList()),
                s => Assert.False(s.Config.HasGeneratedName, s.Config.Name));
        }
        finally
        {
            context.Send(_ => store.Dispose(), null);
        }
    }

    /// <summary>
    /// End-to-end verification against the mock A1 broker running <c>fleet.py</c> with
    /// <c>HMS_FLICKER=1</c> (recommended: <c>HMS_FLICKER_INTERVAL=4 HMS_FLICKER_DURATION=2</c>): verifies that live
    /// <c>HMS_0500_0500_0001_0031</c> flashes parse, log to Activity on every cycle, fire only one OS notification,
    /// throttle subsequent flashes, and stay completely silenced once ignored.
    /// </summary>
    [Fact]
    public async Task FlickeringA1HmsCodeLogsNotifiesOnceThrottlesAndSilencesWhenIgnored()
    {
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("BAMBUBAR_HMS_FLICKER_TEST") == "1",
            "Set BAMBUBAR_HMS_FLICKER_TEST=1 with the mock fleet running in HMS_FLICKER=1 mode (recommended: HMS_FLICKER_INTERVAL=4 HMS_FLICKER_DURATION=2)");

        const string serial = "039F00000000008";
        const string code = "HMS_0500_0500_0001_0031";
        var host = Environment.GetEnvironmentVariable("BAMBUBAR_FLICKER_A1_HOST") ?? "127.0.0.1:18808";
        var accessCode = Environment.GetEnvironmentVariable("BAMBUBAR_FLICKER_A1_CODE") ?? "FLT00008";
        var flickerInterval = int.TryParse(Environment.GetEnvironmentVariable("HMS_FLICKER_INTERVAL"), out var iv) && iv >= 2 ? iv : 20;
        var flickerDuration = int.TryParse(Environment.GetEnvironmentVariable("HMS_FLICKER_DURATION"), out var dur) && dur >= 1 ? dur : 2;
        var maxWaitPolls = Math.Max(60, (flickerInterval * 4 + flickerDuration + 10) * 2); // 500ms per poll
        var silenceWaitMs = (flickerInterval * 2 + 1) * 1000;
        var notifier = new RecordingNotifier();

        using var context = new SerialContext("FlickerFleetTest");
        var store = context.Invoke(() => new PrinterStore(new PrinterStore.Services
        {
            Settings = new AppSettings(null),
            History = new HistoryStore(null),
            Secrets = new MemorySecretStore(),
            Notifier = notifier,
            Arguments = ["--insecure-tls"],
            DiscoveryPorts = [],
        }));
        try
        {
            context.Send(_ =>
            {
                store.Connect(new PrinterConfig
                {
                    Host = host,
                    Serial = serial,
                    Name = "A1 Desk",
                    ModelCode = "N2S",
                }, accessCode);
            }, null);

            // Wait for at least 3 raises and 2 clears of HMS_0500_0500_0001_0031 over real TLS MQTT.
            var raises = 0;
            var clears = 0;
            var sawParsedMessage = false;
            for (var i = 0; i < maxWaitPolls; i++)
            {
                await Task.Delay(500, TestContext.Current.CancellationToken);
                (raises, clears, sawParsedMessage) = context.Invoke(() =>
                {
                    var entries = store.Activity.Entries.Where(e => e.Category == ActivityLog.Category.Issue).ToList();
                    var r = entries.Count(e => e.Summary.StartsWith($"{code}:", StringComparison.Ordinal));
                    var c = entries.Count(e => e.Summary == $"Cleared {code}");
                    var parsed = entries.Any(e => e.Summary.Contains("Studio / Suite is not compatible", StringComparison.Ordinal));
                    return (r, c, parsed);
                });
                if (raises >= 3 && clears >= 2) break;
            }

            Assert.True(raises >= 3, $"Expected at least 3 live HMS raises within {maxWaitPolls / 2}s (interval={flickerInterval}s, duration={flickerDuration}s), got {raises}");
            Assert.True(clears >= 2, $"Expected at least 2 live HMS clears within {maxWaitPolls / 2}s (interval={flickerInterval}s, duration={flickerDuration}s), got {clears}");
            Assert.True(sawParsedMessage, "Expected real Bambu HMS catalog message for HMS_0500_0500_0001_0031");

            // Exactly one OS notification fired despite 3+ live flashes.
            var post = Assert.Single(notifier.Posts);
            Assert.Equal($"{code}.{serial}", post.Id);
            Assert.Contains("Studio / Suite is not compatible", post.Body, StringComparison.Ordinal);

            // Ignore the code and wait across two more full flicker intervals: completely silenced.
            Assert.True(context.Invoke(() => store.IgnoreCode(serial, code)));
            var entriesAfterIgnore = context.Invoke(() => store.Activity.Entries.Count(e => e.Category == ActivityLog.Category.Issue));
            await Task.Delay(silenceWaitMs, TestContext.Current.CancellationToken);

            var entriesLater = context.Invoke(() => store.Activity.Entries.Count(e => e.Category == ActivityLog.Category.Issue));
            var activeIssues = context.Invoke(() => store.Session(serial)!.Status!.Issues.ToList());
            Assert.Equal(entriesAfterIgnore, entriesLater);
            Assert.Empty(activeIssues);
            Assert.Single(notifier.Posts);
        }
        finally
        {
            context.Send(_ => store.Dispose(), null);
        }
    }
}
