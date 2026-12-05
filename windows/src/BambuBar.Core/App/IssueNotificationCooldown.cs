using BambuBar.Core.Model;

namespace BambuBar.Core.App;

/// <summary>
/// Per-printer, per-issue repeat-notification cooldown. Pure and clock-injectable so tests can exercise transient
/// HMS flicker without real sleeps. Matches the Mac's <c>IssueNotificationCooldown</c>.
/// </summary>
public sealed class IssueNotificationCooldown
{
    /// <summary>Matches <c>PrinterSession</c>'s 6-hour dismissal expiry.</summary>
    public static readonly TimeSpan DefaultCooldown = TimeSpan.FromHours(6);

    private readonly TimeSpan _cooldown;
    private readonly Dictionary<(string Serial, string IssueKey), DateTimeOffset> _lastNotified = [];

    public IssueNotificationCooldown(TimeSpan? cooldown = null) =>
        _cooldown = cooldown ?? DefaultCooldown;

    /// <summary>Canonical key used for cooldown deduplication: normalized HMS code when valid, else raw issue id.</summary>
    public static string CanonicalKey(string issueId) =>
        HmsCatalog.NormalizeCode(issueId) ?? issueId;

    /// <summary>Whether <c>(serial, issueId)</c> has already triggered an OS notification within the cooldown window.</summary>
    public bool IsOnCooldown(string serial, string issueId, DateTimeOffset now) =>
        _lastNotified.TryGetValue((serial, CanonicalKey(issueId)), out var last) && now - last < _cooldown;

    /// <summary>
    /// Picks the highest-priority newly raised serious/fatal issue that is not on cooldown and records its timestamp.
    /// Filters out cooled-down issues before picking the first candidate so a flickering code can never shadow a
    /// brand-new real fault arriving in the same report.
    /// </summary>
    public PrinterIssue? NextIssueToNotify(
        string serial,
        IReadOnlyList<PrinterIssue> oldIssues,
        IReadOnlyList<PrinterIssue> freshIssues,
        DateTimeOffset now)
    {
        PruneExpired(now);
        var oldKeys = oldIssues.Select(i => CanonicalKey(i.Id)).ToHashSet(StringComparer.Ordinal);
        var candidate = freshIssues.FirstOrDefault(issue =>
            issue.Severity <= IssueSeverity.Serious
            && !oldKeys.Contains(CanonicalKey(issue.Id))
            && !IsOnCooldown(serial, issue.Id, now));
        if (candidate is null) return null;
        _lastNotified[(serial, CanonicalKey(candidate.Id))] = now;
        return candidate;
    }

    /// <summary>Clears the cooldown for one issue on one printer (called on <see cref="PrinterStore.Unignore"/>).</summary>
    public void Clear(string serial, string issueId) =>
        _lastNotified.Remove((serial, CanonicalKey(issueId)));

    /// <summary>Clears all cooldown entries for a removed printer (called on <see cref="PrinterStore.Forget"/>).</summary>
    public void Clear(string serial)
    {
        var keys = _lastNotified.Keys.Where(k => string.Equals(k.Serial, serial, StringComparison.Ordinal)).ToList();
        foreach (var key in keys) _lastNotified.Remove(key);
    }

    private void PruneExpired(DateTimeOffset now)
    {
        var expired = _lastNotified.Where(kv => now - kv.Value >= _cooldown).Select(kv => kv.Key).ToList();
        foreach (var key in expired) _lastNotified.Remove(key);
    }
}
