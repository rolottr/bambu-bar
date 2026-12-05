import Foundation

/// Per-printer, per-issue repeat-notification cooldown.
/// Pure and clock-injectable so unit tests can exercise transient HMS flicker without sleeping.
struct IssueNotificationCooldown {
    /// Matches `PrinterSession.dismissalExpiry` (6 hours).
    static let defaultCooldown: TimeInterval = 6 * 3600

    private struct Key: Hashable {
        let serial: String
        let issueKey: String
    }

    let cooldown: TimeInterval
    private var lastNotified: [Key: Date] = [:]

    init(cooldown: TimeInterval = Self.defaultCooldown) {
        self.cooldown = cooldown
    }

    /// Canonical key used for cooldown deduplication: normalized HMS code when valid, otherwise the raw issue id.
    static func canonicalKey(for issueID: String) -> String {
        HMSCatalog.normalizeCode(issueID) ?? issueID
    }

    /// Whether `(serial, issueID)` has already triggered an OS notification within `cooldown`.
    func isOnCooldown(serial: String, issueID: String, now: Date) -> Bool {
        let key = Key(serial: serial, issueKey: Self.canonicalKey(for: issueID))
        guard let last = lastNotified[key] else { return false }
        return now.timeIntervalSince(last) < cooldown
    }

    /// Picks the highest-priority newly raised serious/fatal issue that is not on cooldown and records its
    /// notification timestamp. Filters out cooled-down issues before selecting `.first`, so a flickering code
    /// can never shadow a brand-new real fault arriving in the same report.
    mutating func nextIssueToNotify(
        serial: String,
        oldIssues: [PrinterIssue],
        newIssues: [PrinterIssue],
        now: Date
    ) -> PrinterIssue? {
        pruneExpired(now: now)
        let oldKeys = Set(oldIssues.map { Self.canonicalKey(for: $0.id) })
        let fresh = newIssues.filter { issue in
            issue.severity <= .serious && !oldKeys.contains(Self.canonicalKey(for: issue.id))
        }
        guard let candidate = fresh.first(where: { !isOnCooldown(serial: serial, issueID: $0.id, now: now) }) else {
            return nil
        }
        lastNotified[Key(serial: serial, issueKey: Self.canonicalKey(for: candidate.id))] = now
        return candidate
    }

    /// Clears the cooldown for one issue on one printer (called on `unignore`).
    mutating func clear(serial: String, issueID: String) {
        lastNotified.removeValue(forKey: Key(serial: serial, issueKey: Self.canonicalKey(for: issueID)))
    }

    /// Clears all cooldown entries for a removed printer (called on `forget`).
    mutating func clear(serial: String) {
        lastNotified = lastNotified.filter { $0.key.serial != serial }
    }

    private mutating func pruneExpired(now: Date) {
        lastNotified = lastNotified.filter { now.timeIntervalSince($0.value) < cooldown }
    }
}

enum IssueNotificationPolicy {
    enum TapDestination: Equatable {
        case overview
        case activity
    }

    /// Opens `.overview` while the notified issue is still active on the printer, or `.activity` once a transient
    /// issue has already cleared so the user lands right on its Activity row and Ignore button.
    static func tapDestination(issueID: String, activeIssues: [PrinterIssue]?) -> TapDestination {
        let targetKey = IssueNotificationCooldown.canonicalKey(for: issueID)
        let isStillActive = activeIssues?.contains { IssueNotificationCooldown.canonicalKey(for: $0.id) == targetKey } ?? false
        return isStillActive ? .overview : .activity
    }
}
