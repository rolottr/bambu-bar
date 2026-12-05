import Foundation

/// Per-printer, per-issue repeat-notification cooldown with transient-vs-sustained fault awareness.
/// Pure and clock-injectable so unit tests can exercise transient HMS flicker and sustained faults without sleeping.
struct IssueNotificationCooldown {
    /// Matches `PrinterSession.dismissalExpiry` (6 hours).
    static let defaultCooldown: TimeInterval = 6 * 3600
    /// Issues active for at least this long before clearing are treated as real, sustained faults whose cooldown
    /// resets on clear; issues that vanish sooner are treated as transient flickers and keep their 6-hour cooldown.
    static let defaultSustainedClearThreshold: TimeInterval = 60

    private struct Key: Hashable {
        let serial: String
        let issueKey: String
    }

    let cooldown: TimeInterval
    let sustainedClearThreshold: TimeInterval
    private var lastNotified: [Key: Date] = [:]
    private var activeRaisedAt: [Key: Date] = [:]

    init(
        cooldown: TimeInterval = Self.defaultCooldown,
        sustainedClearThreshold: TimeInterval = Self.defaultSustainedClearThreshold
    ) {
        self.cooldown = cooldown
        self.sustainedClearThreshold = sustainedClearThreshold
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

    /// Updates active/cleared issue tracking for `(serial, oldIssues -> newIssues)` and, when `canNotify` is true,
    /// returns the highest-priority newly raised serious/fatal issue that is not on cooldown and records its timestamp.
    ///
    /// - Clearing an issue that stayed active for `>= sustainedClearThreshold` clears its cooldown so genuine future
    ///   recurrences (e.g., a second filament runout on a long print) still notify immediately.
    /// - Clearing a transient issue in `< sustainedClearThreshold` keeps the 6-hour cooldown armed.
    /// - Cooled-down issues are filtered out before selecting `.first`, so a flickering code can never shadow a
    ///   brand-new real fault arriving in the same report.
    mutating func nextIssueToNotify(
        serial: String,
        oldIssues: [PrinterIssue],
        newIssues: [PrinterIssue],
        now: Date,
        canNotify: Bool = true
    ) -> PrinterIssue? {
        pruneExpired(now: now)
        let newKeys = Set(newIssues.map { Self.canonicalKey(for: $0.id) })

        let clearedKeys = activeRaisedAt.keys.filter { $0.serial == serial && !newKeys.contains($0.issueKey) }
        for key in clearedKeys {
            if let raised = activeRaisedAt.removeValue(forKey: key),
               now.timeIntervalSince(raised) >= sustainedClearThreshold {
                lastNotified.removeValue(forKey: key)
            }
        }

        for issue in newIssues {
            let key = Key(serial: serial, issueKey: Self.canonicalKey(for: issue.id))
            if activeRaisedAt[key] == nil {
                activeRaisedAt[key] = now
            }
        }

        guard canNotify else { return nil }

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

    /// Clears cooldown and active tracking for one issue on one printer (called on `unignore`).
    mutating func clear(serial: String, issueID: String) {
        let key = Key(serial: serial, issueKey: Self.canonicalKey(for: issueID))
        lastNotified.removeValue(forKey: key)
        activeRaisedAt.removeValue(forKey: key)
    }

    /// Clears all cooldown and active tracking entries for a removed printer (called on `forget`).
    mutating func clear(serial: String) {
        lastNotified = lastNotified.filter { $0.key.serial != serial }
        activeRaisedAt = activeRaisedAt.filter { $0.key.serial != serial }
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
