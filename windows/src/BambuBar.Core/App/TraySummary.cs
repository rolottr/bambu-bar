using BambuBar.Core.Model;
using BambuBar.Core.Protocol;

namespace BambuBar.Core.App;

/// <summary>
/// Shared fleet ordering, stale-finished aging, and tray hover tooltip formatting used by the Windows and Linux apps.
/// Keeps raw <see cref="PrinterStatus.State"/> untouched while letting finished prints age into "Ready" for tray hover
/// and fleet sorting after <see cref="DefaultFinishedStaleAfter"/>.
/// </summary>
public static class TraySummary
{
    /// <summary>After this long in <see cref="JobState.Finished"/>, a printer sorts and summarizes as Ready in the tray
    /// tooltip and fleet list (firmware otherwise reports <c>FINISH</c> indefinitely).</summary>
    public static readonly TimeSpan DefaultFinishedStaleAfter = TimeSpan.FromHours(4);

    /// <summary>Windows <c>NOTIFYICONDATA.szTip</c> allows 127 UTF-16 characters plus NUL.</summary>
    public const int WindowsMaxLength = 127;

    /// <summary>Remaining minutes for "finishing soonest" comparisons. Zero/unknown remaining time during preparing or
    /// early printing sorts after known ETAs, while 99–100% printing at 0m counts as genuinely &lt;1m left.</summary>
    public static int EffectiveRemainingMinutes(PrinterStatus status)
    {
        if (status.RemainingMinutes > 0) return status.RemainingMinutes;
        return status.State == JobState.Printing && status.Progress >= 99 ? 0 : int.MaxValue;
    }

    /// <summary>When <paramref name="session"/>'s current finished job ended: matching <see cref="JobRecord.EndedAt"/>
    /// from history when available, else when the session first observed <see cref="JobState.Finished"/>.</summary>
    public static DateTimeOffset? FinishedAt(PrinterStore store, PrinterSession session)
    {
        if (!session.IsOnline || session.Status is not { State: JobState.Finished } status) return null;
        var last = store.HistoryFor(session.Id).FirstOrDefault();
        if (last is { Outcome: JobOutcome.Finished, EndedAt: { } ended }
            && (status.TaskId is null || last.TaskId is null || string.Equals(status.TaskId, last.TaskId, StringComparison.Ordinal))
            && (status.JobName.Length == 0 || string.Equals(status.JobName, last.Name, StringComparison.Ordinal)))
        {
            return ended;
        }
        return session.FinishedSince;
    }

    /// <summary>True when <paramref name="session"/> has sat in <see cref="JobState.Finished"/> for at least
    /// <paramref name="threshold"/> (default <see cref="DefaultFinishedStaleAfter"/>).</summary>
    public static bool IsStaleFinished(PrinterStore store, PrinterSession session, DateTimeOffset? now = null, TimeSpan? threshold = null)
    {
        var cutoff = threshold ?? DefaultFinishedStaleAfter;
        if (cutoff <= TimeSpan.Zero) return false;
        if (FinishedAt(store, session) is not { } ended) return false;
        return (now ?? store.Now) - ended >= cutoff;
    }

    /// <summary>True while any online printer is in <see cref="JobState.Finished"/> and has not yet aged into stale
    /// ready state, so the tray can schedule a low-frequency re-evaluation.</summary>
    public static bool HasFreshFinished(PrinterStore store, DateTimeOffset? now = null, TimeSpan? threshold = null)
    {
        var ts = now ?? store.Now;
        foreach (var session in store.Sessions)
        {
            if (session.IsOnline && session.Status?.State == JobState.Finished && !IsStaleFinished(store, session, ts, threshold))
                return true;
        }
        return false;
    }

    /// <summary>Where the printer sorts in the fleet: failures and issues first, then paused, then active prints by
    /// soonest finish (printing before preparing on ties), then recently finished, then idle/stale-finished, then
    /// connecting and offline.</summary>
    public static (int Group, int Minutes, int SubOrder) AttentionRank(PrinterStore store, PrinterSession session,
        DateTimeOffset? now = null, TimeSpan? finishedStaleAfter = null)
    {
        if (session.Status is not { } s || !session.IsOnline)
            return session.Phase is PrinterConnection.Phase.Connecting ? (5, 0, 0) : (6, 0, 0);
        if (s.State == JobState.Failed && !s.Canceled) return (0, 0, 0);
        if (s.State == JobState.Paused || s.MostSevereIssue is { Severity: <= IssueSeverity.Serious })
        {
            var urgency = s.MostSevereIssue?.Severity switch
            {
                IssueSeverity.Fatal => 0,
                IssueSeverity.Serious => 1,
                _ => 2,
            };
            return (1, urgency, EffectiveRemainingMinutes(s));
        }
        return s.State switch
        {
            JobState.Printing => (2, EffectiveRemainingMinutes(s), 0),
            JobState.Preparing => (2, EffectiveRemainingMinutes(s), 1),
            JobState.Finished => IsStaleFinished(store, session, now, finishedStaleAfter) ? (4, 0, 0) : (3, 0, 0),
            _ => (4, 0, 0),
        };
    }

    public static bool NeedsAttention(PrinterStore store, PrinterSession session, DateTimeOffset? now = null) =>
        AttentionRank(store, session, now).Group <= 1;

    /// <summary>Every printer ordered by attention, soonest finish, then natural alphabetical name.</summary>
    public static List<PrinterSession> FleetOrder(PrinterStore store, DateTimeOffset? now = null, TimeSpan? finishedStaleAfter = null)
    {
        var ts = now ?? store.Now;
        return [.. store.Sessions
            .OrderBy(s => AttentionRank(store, s, ts, finishedStaleAfter))
            .ThenBy(s => s.Config.Name, NaturalComparer.Instance)];
    }

    private static bool IsReadyRow(PrinterStore store, PrinterSession session, DateTimeOffset ts, TimeSpan? finishedStaleAfter)
    {
        if (!session.IsOnline || session.Status is not { } s) return false;
        if (s.State == JobState.Idle) return true;
        if (s.State == JobState.Failed && s.Canceled) return true;
        return s.State == JobState.Finished && IsStaleFinished(store, session, ts, finishedStaleAfter);
    }

    /// <summary>Full single-printer line: "P2S Workshop · 64% · 1h 02m · Done 14:32", or the link/ready state.</summary>
    public static string SingleLine(PrinterSession? session, bool staleFinished = false)
    {
        if (session is null) return "Bambu Bar · " + Loc.T("No printer set up");
        if (session.Status is not { } s || !session.IsOnline) return $"{session.Config.Name} · {session.LinkSummary}";
        var parts = new List<string> { session.Config.Name };
        if (s.State.IsActive())
        {
            parts.Add(s.State == JobState.Paused ? s.State.Title() : $"{s.Progress}%");
            if (s.RemainingMinutes > 0 && s.State != JobState.Paused) parts.Add(Format.Duration(s.RemainingMinutes));
            if (s.State == JobState.Printing && s.EstimatedEnd is { } end) parts.Add(Loc.F("Done %@", Format.Finish(end)));
        }
        else if (s.State == JobState.Finished && staleFinished)
        {
            parts.Add(JobState.Idle.Title());
        }
        else
        {
            parts.Add(s.StateTitle);
        }
        return string.Join(" · ", parts);
    }

    /// <summary>Compact per-printer line for multi-printer tooltips (drops "Done HH:MM" so more printers fit).</summary>
    public static string CompactLine(PrinterSession session, bool staleFinished = false, int? maxLength = null)
    {
        string suffix;
        if (session.Status is not { } s || !session.IsOnline)
        {
            suffix = $" · {session.LinkSummary}";
        }
        else if (s.State == JobState.Paused)
        {
            suffix = $" · {s.State.Title()} · {s.Progress}%";
        }
        else if (s.State == JobState.Printing)
        {
            suffix = s.RemainingMinutes > 0
                ? $" · {s.Progress}% · {Format.Duration(s.RemainingMinutes)}"
                : $" · {s.Progress}%";
        }
        else if (s.State == JobState.Preparing)
        {
            suffix = s.Progress > 0
                ? $" · {s.State.Title()} · {s.Progress}%"
                : s.RemainingMinutes > 0
                    ? $" · {s.State.Title()} · {Format.Duration(s.RemainingMinutes)}"
                    : $" · {s.State.Title()}";
        }
        else if (s.State == JobState.Finished && staleFinished)
        {
            suffix = $" · {JobState.Idle.Title()}";
        }
        else
        {
            suffix = $" · {s.StateTitle}";
        }

        var name = session.Config.Name;
        var full = name + suffix;
        if (maxLength is not { } limit || full.Length <= limit) return full;
        if (limit <= 1) return SafePrefix(full, limit);
        var nameBudget = limit - suffix.Length;
        if (nameBudget >= 2)
        {
            var shortened = SafePrefix(name, nameBudget - 1).TrimEnd();
            if (shortened.Length == 0)
            {
                shortened = SafePrefix(name.TrimStart(), nameBudget - 1);
            }
            if (shortened.Length > 0) return shortened + "…" + suffix;
        }
        return SafePrefix(full, limit - 1) + "…";
    }

    /// <summary>Windows tray tooltip for a single session (Tray settings page preview and single-printer fallback).</summary>
    public static string WindowsText(PrinterSession? session, bool staleFinished = false, int maxLength = WindowsMaxLength)
    {
        var line = SingleLine(session, staleFinished);
        var text = line.StartsWith("Bambu Bar", StringComparison.Ordinal) ? line : "Bambu Bar\n" + line;
        return Clamp(text, maxLength);
    }

    /// <summary>Windows tray tooltip across all configured printers, strictly within <paramref name="maxLength"/>
    /// characters (127 for Win32 <c>NOTIFYICONDATA.szTip</c>).</summary>
    public static string WindowsText(PrinterStore store, DateTimeOffset? now = null, TimeSpan? finishedStaleAfter = null,
        int maxLength = WindowsMaxLength)
    {
        if (store.Sessions.Count == 0) return Clamp("Bambu Bar · " + Loc.T("No printer set up"), maxLength);
        var ts = now ?? store.Now;
        if (store.Sessions.Count == 1)
        {
            var only = store.Sessions[0];
            return WindowsText(only, IsStaleFinished(store, only, ts, finishedStaleAfter), maxLength);
        }

        const string header = "Bambu Bar";
        var ordered = FleetOrder(store, ts, finishedStaleAfter);
        var stale = ordered.Select(s => IsStaleFinished(store, s, ts, finishedStaleAfter)).ToArray();
        var ready = ordered.Select(s => IsReadyRow(store, s, ts, finishedStaleAfter)).ToArray();
        var lines = new string[ordered.Count];
        for (var i = 0; i < ordered.Count; i++) lines[i] = CompactLine(ordered[i], stale[i]);

        // 1. Everything fits as-is.
        var all = header + "\n" + string.Join("\n", lines);
        if (all.Length <= maxLength) return all;

        // 2. If there is a trailing block of 2+ ready printers, collapse it to "N ready" when that lets everything fit.
        var trailingReady = 0;
        for (var i = ordered.Count - 1; i >= 0 && ready[i]; i--) trailingReady++;
        if (trailingReady >= 2)
        {
            var keptCount = ordered.Count - trailingReady;
            var summary = Loc.P("%lld ready", trailingReady);
            var candidate = keptCount == 0
                ? $"{header}\n{summary}"
                : $"{header}\n{string.Join("\n", lines[..keptCount])}\n{summary}";
            if (candidate.Length <= maxLength) return candidate;
        }

        // 3. Greedily include lines from the top while reserving clean line-boundary room for the overflow summary.
        string OverflowFor(int omittedStart)
        {
            var remaining = ordered.Count - omittedStart;
            var allReady = true;
            for (var j = omittedStart; j < ordered.Count; j++)
            {
                if (!ready[j]) { allReady = false; break; }
            }
            return allReady ? Loc.P("%lld ready", remaining) : Loc.F("+%lld more", remaining);
        }

        var chosen = new List<string>();
        var currentLength = header.Length;
        for (var i = 0; i < ordered.Count; i++)
        {
            var line = lines[i];
            var nextLength = currentLength + 1 + line.Length;
            if (i == ordered.Count - 1)
            {
                if (nextLength <= maxLength)
                {
                    chosen.Add(line);
                    currentLength = nextLength;
                }
                break;
            }
            var overflow = OverflowFor(i + 1);
            if (nextLength + 1 + overflow.Length <= maxLength)
            {
                chosen.Add(line);
                currentLength = nextLength;
            }
            else
            {
                // Ensure at least the top-priority printer is shown by shortening its name if needed.
                if (chosen.Count == 0)
                {
                    var budget = maxLength - header.Length - 1 - 1 - overflow.Length;
                    if (budget >= 4)
                    {
                        chosen.Add(CompactLine(ordered[0], stale[0], budget));
                    }
                }
                break;
            }
        }

        if (chosen.Count < ordered.Count)
        {
            var overflow = OverflowFor(chosen.Count);
            chosen.Add(overflow);
        }
        return Clamp(header + "\n" + string.Join("\n", chosen), maxLength);
    }

    /// <summary>Multiline tooltip body for Linux StatusNotifierItem (no 127-character limit).</summary>
    public static string LinuxTooltip(PrinterStore store, DateTimeOffset? now = null, TimeSpan? finishedStaleAfter = null)
    {
        if (store.Sessions.Count == 0) return "Bambu Bar";
        var ts = now ?? store.Now;
        if (store.Sessions.Count == 1)
        {
            var only = store.Sessions[0];
            return SingleLine(only, IsStaleFinished(store, only, ts, finishedStaleAfter));
        }
        var ordered = FleetOrder(store, ts, finishedStaleAfter);
        return string.Join("\n", ordered.Select(s => CompactLine(s, IsStaleFinished(store, s, ts, finishedStaleAfter))));
    }

    /// <summary>Returns a prefix of at most <paramref name="maxChars"/> UTF-16 code units without leaving an
    /// unpaired high surrogate at the cut boundary.</summary>
    internal static string SafePrefix(string text, int maxChars)
    {
        if (maxChars <= 0 || text.Length == 0) return "";
        var len = Math.Min(maxChars, text.Length);
        if (len > 0 && char.IsHighSurrogate(text[len - 1])) len--;
        return text[..len];
    }

    private static string Clamp(string text, int maxLength)
    {
        if (text.Length <= maxLength) return text;
        if (maxLength <= 0) return "";
        if (maxLength == 1) return SafePrefix(text, 1);
        return SafePrefix(text, maxLength - 1) + "…";
    }
}
