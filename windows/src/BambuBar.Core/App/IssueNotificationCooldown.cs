using BambuBar.Core.Model;

namespace BambuBar.Core.App;

/// <summary>
/// Per-printer, per-issue repeat-notification cooldown with transient-vs-sustained fault awareness. Pure and
/// clock-injectable so tests can exercise transient HMS flicker and sustained faults without real sleeps. Matches the
/// Mac's <c>IssueNotificationCooldown</c>.
/// </summary>
public sealed class IssueNotificationCooldown
{
    /// <summary>Matches <c>PrinterSession</c>'s 6-hour dismissal expiry.</summary>
    public static readonly TimeSpan DefaultCooldown = TimeSpan.FromHours(6);
    /// <summary>
    /// Issues active for at least this long before clearing are treated as real, sustained faults whose cooldown resets
    /// on clear; issues that vanish sooner are treated as transient flickers and keep their 6-hour cooldown.
    /// </summary>
    public static readonly TimeSpan DefaultSustainedClearThreshold = TimeSpan.FromSeconds(60);

    private readonly TimeSpan _cooldown;
    private readonly TimeSpan _sustainedClearThreshold;
    private readonly Dictionary<(string Serial, string IssueKey), DateTimeOffset> _lastNotified = [];
    private readonly Dictionary<(string Serial, string IssueKey), DateTimeOffset> _activeRaisedAt = [];

    public IssueNotificationCooldown(TimeSpan? cooldown = null, TimeSpan? sustainedClearThreshold = null)
    {
        _cooldown = cooldown ?? DefaultCooldown;
        _sustainedClearThreshold = sustainedClearThreshold ?? DefaultSustainedClearThreshold;
    }

    /// <summary>Canonical key used for cooldown deduplication: normalized HMS code when valid, else raw issue id.</summary>
    public static string CanonicalKey(string issueId) =>
        HmsCatalog.NormalizeCode(issueId) ?? issueId;

    /// <summary>Whether <c>(serial, issueId)</c> has already triggered an OS notification within the cooldown window.</summary>
    public bool IsOnCooldown(string serial, string issueId, DateTimeOffset now) =>
        _lastNotified.TryGetValue((serial, CanonicalKey(issueId)), out var last) && now - last < _cooldown;

    /// <summary>
    /// Updates active/cleared issue tracking for <c>(serial, oldIssues -> freshIssues)</c> and, when
    /// <paramref name="canNotify"/> is true, picks the highest-priority newly raised serious/fatal issue that is not on
    /// cooldown and records its timestamp.
    /// Clearing an issue that stayed active for <c>&gt;= 60s</c> resets its cooldown so genuine recurrences still notify;
    /// clearing in <c>&lt; 60s</c> keeps the 6-hour cooldown armed. Filters out cooled-down issues before picking the
    /// first candidate so a flickering code can never shadow a brand-new real fault arriving in the same report.
    /// </summary>
    public PrinterIssue? NextIssueToNotify(
        string serial,
        IReadOnlyList<PrinterIssue> oldIssues,
        IReadOnlyList<PrinterIssue> freshIssues,
        DateTimeOffset now,
        bool canNotify = true)
    {
        PruneExpired(now);
        var freshKeys = freshIssues.Select(i => CanonicalKey(i.Id)).ToHashSet(StringComparer.Ordinal);

        var clearedKeys = _activeRaisedAt.Keys
            .Where(k => string.Equals(k.Serial, serial, StringComparison.Ordinal) && !freshKeys.Contains(k.IssueKey))
            .ToList();
        foreach (var key in clearedKeys)
        {
            if (_activeRaisedAt.Remove(key, out var raised) && now - raised >= _sustainedClearThreshold)
                _lastNotified.Remove(key);
        }

        foreach (var issue in freshIssues)
        {
            var key = (serial, CanonicalKey(issue.Id));
            _activeRaisedAt.TryAdd(key, now);
        }

        if (!canNotify) return null;

        var oldKeys = oldIssues.Select(i => CanonicalKey(i.Id)).ToHashSet(StringComparer.Ordinal);
        var candidate = freshIssues.FirstOrDefault(issue =>
            issue.Severity <= IssueSeverity.Serious
            && !oldKeys.Contains(CanonicalKey(issue.Id))
            && !IsOnCooldown(serial, issue.Id, now));
        if (candidate is null) return null;
        _lastNotified[(serial, CanonicalKey(candidate.Id))] = now;
        return candidate;
    }

    /// <summary>Clears cooldown and active tracking for one issue on one printer (called on <see cref="PrinterStore.Unignore"/>).</summary>
    public void Clear(string serial, string issueId)
    {
        var key = (serial, CanonicalKey(issueId));
        _lastNotified.Remove(key);
        _activeRaisedAt.Remove(key);
    }

    /// <summary>Clears all cooldown and active tracking entries for a removed printer (called on <see cref="PrinterStore.Forget"/>).</summary>
    public void Clear(string serial)
    {
        var notifiedKeys = _lastNotified.Keys.Where(k => string.Equals(k.Serial, serial, StringComparison.Ordinal)).ToList();
        foreach (var key in notifiedKeys) _lastNotified.Remove(key);
        var activeKeys = _activeRaisedAt.Keys.Where(k => string.Equals(k.Serial, serial, StringComparison.Ordinal)).ToList();
        foreach (var key in activeKeys) _activeRaisedAt.Remove(key);
    }

    private void PruneExpired(DateTimeOffset now)
    {
        var expired = _lastNotified.Where(kv => now - kv.Value >= _cooldown).Select(kv => kv.Key).ToList();
        foreach (var key in expired) _lastNotified.Remove(key);
    }
}
