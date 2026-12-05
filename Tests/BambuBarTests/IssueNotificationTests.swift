import Foundation
import UserNotifications
import XCTest

final class IssueNotificationTests: XCTestCase {

    private static let a1Serial = "039F00000000008"
    private static let p2sSerial = "22E00A000000001"
    private static let flickerCode = "HMS_0500_0500_0001_0031"
    private static let filamentCode = "HMS_0700_2300_0002_0001"

    private func makeCatalog() -> HMSCatalog {
        HMSCatalog(bundle: Bundle(for: Self.self))
    }

    private func parseStatus(hms: [[String: Any]]) -> PrinterStatus {
        var doc = ReportDocument()
        doc.apply([
            "print": [
                "command": "push_status",
                "msg": 0,
                "gcode_state": "FINISH",
                "subtask_name": "Desk Organizer",
                "mc_percent": 100,
                "hms": hms,
            ],
        ])
        return ReportParser.status(from: doc, hms: makeCatalog(), serial: Self.a1Serial)
    }

    // MARK: - Cooldown & Flicker Replication

    @MainActor
    func testFlickeringHMS0500050000010031NotifiesOnceWithinSixHoursWhileActivityRecordsEveryFlash() {
        let hmsPayload: [[String: Any]] = [["attr": 0x05000500, "code": 0x00010031]]
        let clearStatus = parseStatus(hms: [])
        let flashStatus = parseStatus(hms: hmsPayload)

        // Confirm real HMS catalog parsing for Issue #27.
        XCTAssertEqual(flashStatus.issues.map(\.id), [Self.flickerCode])
        XCTAssertEqual(flashStatus.issues.first?.severity, .fatal)
        XCTAssertTrue(
            flashStatus.issues.first?.message.contains("Studio / Suite is not compatible") == true,
            "Unexpected HMS catalog text: \(flashStatus.issues.first?.message ?? "<nil>")"
        )

        var cooldown = IssueNotificationCooldown()
        let activity = ActivityLog(capacity: 50)
        var now = Date(timeIntervalSince1970: 1_800_000_000)
        var notifiedIDs: [String] = []
        var unthrottledCount = 0
        var previous = clearStatus

        func process(_ next: PrinterStatus) {
            let oldIDs = Set(previous.issues.map(\.id))
            let newIDs = Set(next.issues.map(\.id))
            for issue in next.issues where !oldIDs.contains(issue.id) {
                activity.record(
                    category: .issue,
                    printerName: "A1 Desk",
                    summary: "\(issue.id): \(issue.message)",
                    printerSerial: Self.a1Serial,
                    issueId: HMSCatalog.normalizeCode(issue.id)
                )
            }
            for issue in previous.issues where !newIDs.contains(issue.id) {
                activity.record(
                    category: .issue,
                    printerName: "A1 Desk",
                    summary: "Cleared \(issue.id)",
                    printerSerial: Self.a1Serial,
                    issueId: HMSCatalog.normalizeCode(issue.id)
                )
            }
            let rawFresh = next.issues.filter { issue in
                issue.severity <= .serious && !previous.issues.contains { $0.id == issue.id }
            }
            if rawFresh.first != nil { unthrottledCount += 1 }
            if let notified = cooldown.nextIssueToNotify(
                serial: Self.a1Serial,
                oldIssues: previous.issues,
                newIssues: next.issues,
                now: now
            ) {
                notifiedIDs.append(notified.id)
            }
            previous = next
        }

        // Flash 1 at t=0, then three more 2-second flashes every 20 seconds.
        process(flashStatus)
        for _ in 0..<3 {
            now = now.addingTimeInterval(2)
            process(clearStatus)
            now = now.addingTimeInterval(18)
            process(flashStatus)
        }

        // Without cooldown, every flash would have notified (4 times); with cooldown, only once.
        XCTAssertEqual(unthrottledCount, 4)
        XCTAssertEqual(notifiedIDs, [Self.flickerCode])
        // Activity log still records every raise and clear.
        let raises = activity.allEntries.filter { $0.summary.hasPrefix("\(Self.flickerCode):") }
        let clears = activity.allEntries.filter { $0.summary == "Cleared \(Self.flickerCode)" }
        XCTAssertEqual(raises.count, 4)
        XCTAssertEqual(clears.count, 3)

        // At 5h 59m 59s, still suppressed.
        now = Date(timeIntervalSince1970: 1_800_000_000 + 6 * 3600 - 2)
        process(clearStatus)
        now = Date(timeIntervalSince1970: 1_800_000_000 + 6 * 3600 - 1)
        process(flashStatus)
        XCTAssertEqual(notifiedIDs.count, 1)

        // At exactly 6h 00m 00s, recurring unignored issue may notify once again.
        process(clearStatus)
        now = Date(timeIntervalSince1970: 1_800_000_000 + 6 * 3600)
        process(flashStatus)
        XCTAssertEqual(notifiedIDs, [Self.flickerCode, Self.flickerCode])
    }

    func testCooledDownFlickerNeverShadowsBrandNewFaultInSameReport() {
        var cooldown = IssueNotificationCooldown()
        let t0 = Date(timeIntervalSince1970: 1_800_000_000)

        let flicker = PrinterIssue(id: Self.flickerCode, severity: .fatal, message: "Incompatible Studio", wikiURL: nil)
        let filament = PrinterIssue(id: Self.filamentCode, severity: .serious, message: "Filament ran out", wikiURL: nil)

        // Flash 1 puts the fatal flicker on cooldown.
        let first = cooldown.nextIssueToNotify(serial: Self.a1Serial, oldIssues: [], newIssues: [flicker], now: t0)
        XCTAssertEqual(first?.id, Self.flickerCode)

        // 20 seconds later, both the cooled-down fatal flicker AND a brand-new serious fault arrive together.
        // Because cooled-down issues are filtered before picking `.first`, the new fault notifies immediately.
        let second = cooldown.nextIssueToNotify(
            serial: Self.a1Serial,
            oldIssues: [],
            newIssues: [flicker, filament],
            now: t0.addingTimeInterval(20)
        )
        XCTAssertEqual(second?.id, Self.filamentCode)
        XCTAssertTrue(cooldown.isOnCooldown(serial: Self.a1Serial, issueID: Self.flickerCode, now: t0.addingTimeInterval(20)))
        XCTAssertTrue(cooldown.isOnCooldown(serial: Self.a1Serial, issueID: Self.filamentCode, now: t0.addingTimeInterval(20)))
    }

    func testDifferentCodesPrintersAndNonHMSPrintErrors() {
        var cooldown = IssueNotificationCooldown()
        let t0 = Date(timeIntervalSince1970: 1_800_000_000)

        let flicker = PrinterIssue(id: Self.flickerCode, severity: .fatal, message: "Incompatible Studio", wikiURL: nil)
        let lowercaseFlicker = PrinterIssue(id: "hms_0500_0500_0001_0031", severity: .fatal, message: "Incompatible Studio", wikiURL: nil)
        let printError = PrinterIssue(id: "0300_8003", severity: .serious, message: "Spaghetti detected", wikiURL: nil)
        let notice = PrinterIssue(id: "HMS_0300_0100_0003_0001", severity: .common, message: "Common notice", wikiURL: nil)

        // First flash notifies; lowercase equivalent shares the same canonical key and is throttled.
        XCTAssertEqual(cooldown.nextIssueToNotify(serial: Self.a1Serial, oldIssues: [], newIssues: [flicker], now: t0)?.id, Self.flickerCode)
        XCTAssertNil(cooldown.nextIssueToNotify(serial: Self.a1Serial, oldIssues: [], newIssues: [lowercaseFlicker], now: t0.addingTimeInterval(10)))

        // Same code on another printer notifies immediately.
        XCTAssertEqual(cooldown.nextIssueToNotify(serial: Self.p2sSerial, oldIssues: [], newIssues: [flicker], now: t0.addingTimeInterval(10))?.id, Self.flickerCode)

        // Different code (non-HMS print error) on same printer notifies immediately and then cools down for 6h.
        XCTAssertEqual(cooldown.nextIssueToNotify(serial: Self.a1Serial, oldIssues: [], newIssues: [printError], now: t0.addingTimeInterval(10))?.id, "0300_8003")
        XCTAssertNil(cooldown.nextIssueToNotify(serial: Self.a1Serial, oldIssues: [], newIssues: [printError], now: t0.addingTimeInterval(30)))

        // Common-severity notices never trigger OS notifications.
        XCTAssertNil(cooldown.nextIssueToNotify(serial: Self.a1Serial, oldIssues: [], newIssues: [notice], now: t0.addingTimeInterval(30)))
    }

    func testCooldownResetsOnUnignoreAndPrinterRemoval() {
        var cooldown = IssueNotificationCooldown()
        let t0 = Date(timeIntervalSince1970: 1_800_000_000)
        let flicker = PrinterIssue(id: Self.flickerCode, severity: .fatal, message: "Incompatible Studio", wikiURL: nil)
        let filament = PrinterIssue(id: Self.filamentCode, severity: .serious, message: "Filament ran out", wikiURL: nil)

        XCTAssertNotNil(cooldown.nextIssueToNotify(serial: Self.a1Serial, oldIssues: [], newIssues: [flicker], now: t0))
        XCTAssertNotNil(cooldown.nextIssueToNotify(serial: Self.a1Serial, oldIssues: [], newIssues: [filament], now: t0))
        XCTAssertNotNil(cooldown.nextIssueToNotify(serial: Self.p2sSerial, oldIssues: [], newIssues: [flicker], now: t0))

        // Unignoring via alternate code format clears only that (serial, code) pair.
        cooldown.clear(serial: Self.a1Serial, issueID: "0500-0500-0001-0031")
        XCTAssertFalse(cooldown.isOnCooldown(serial: Self.a1Serial, issueID: Self.flickerCode, now: t0.addingTimeInterval(10)))
        XCTAssertTrue(cooldown.isOnCooldown(serial: Self.a1Serial, issueID: Self.filamentCode, now: t0.addingTimeInterval(10)))
        XCTAssertTrue(cooldown.isOnCooldown(serial: Self.p2sSerial, issueID: Self.flickerCode, now: t0.addingTimeInterval(10)))

        // Removing a printer clears all its cooldown entries without affecting other printers.
        cooldown.clear(serial: Self.a1Serial)
        XCTAssertFalse(cooldown.isOnCooldown(serial: Self.a1Serial, issueID: Self.filamentCode, now: t0.addingTimeInterval(10)))
        XCTAssertTrue(cooldown.isOnCooldown(serial: Self.p2sSerial, issueID: Self.flickerCode, now: t0.addingTimeInterval(10)))
    }

    // MARK: - Notifier Subtitle, Category, Action Routing & Smart Navigation

    func testNotifierContentAndCategoryForHMSPrintErrorAndGenericNotifications() {
        let category = Notifier.makeHMSIssueCategory()
        XCTAssertEqual(category.identifier, Notifier.hmsIssueCategoryIdentifier)
        XCTAssertEqual(category.actions.map(\.identifier), [Notifier.ignoreActionIdentifier])
        XCTAssertEqual(category.actions.first?.options, [])

        let hmsContent = Notifier.makeContent(
            title: "A1 Desk: Error",
            body: "Studio / Suite is not compatible with this device.",
            issue: Notifier.IssuePayload(serial: Self.a1Serial, issueID: "hms_0500_0500_0001_0031")
        )
        XCTAssertEqual(hmsContent.subtitle, Self.flickerCode)
        XCTAssertEqual(hmsContent.categoryIdentifier, Notifier.hmsIssueCategoryIdentifier)
        XCTAssertEqual(hmsContent.userInfo[Notifier.serialUserInfoKey] as? String, Self.a1Serial)
        XCTAssertEqual(hmsContent.userInfo[Notifier.issueIDUserInfoKey] as? String, "hms_0500_0500_0001_0031")
        XCTAssertEqual(hmsContent.userInfo[Notifier.hmsCodeUserInfoKey] as? String, Self.flickerCode)

        // Non-HMS print error: no HMS subtitle or ignore category, but keeps serial + issueID for smart tap navigation.
        let printErrorContent = Notifier.makeContent(
            title: "Mini: Warning",
            body: "Spaghetti detected",
            issue: Notifier.IssuePayload(serial: Self.a1Serial, issueID: "0300_8003")
        )
        XCTAssertEqual(printErrorContent.subtitle, "")
        XCTAssertEqual(printErrorContent.categoryIdentifier, "")
        XCTAssertEqual(printErrorContent.userInfo[Notifier.serialUserInfoKey] as? String, Self.a1Serial)
        XCTAssertEqual(printErrorContent.userInfo[Notifier.issueIDUserInfoKey] as? String, "0300_8003")
        XCTAssertNil(printErrorContent.userInfo[Notifier.hmsCodeUserInfoKey])

        // Non-issue notification (finished/paused/started/test): plain banner with no issue metadata.
        let finishedContent = Notifier.makeContent(title: "Print finished", body: "Benchy finished.")
        XCTAssertEqual(finishedContent.subtitle, "")
        XCTAssertEqual(finishedContent.categoryIdentifier, "")
        XCTAssertTrue(finishedContent.userInfo.isEmpty)
    }

    @MainActor
    func testNotifierResponseRoutingForIgnoreOpenIssueDefaultAndDismiss() {
        let notifier = Notifier()
        var ignored: [(String, String)] = []
        var openedIssues: [(String, String)] = []
        var openedDefaultCount = 0

        notifier.onIgnoreIssue = { ignored.append(($0, $1)) }
        notifier.onOpenIssue = { openedIssues.append(($0, $1)) }
        notifier.onOpenDefault = { openedDefaultCount += 1 }

        let hmsContent = Notifier.makeContent(
            title: "A1 Desk: Error",
            body: "Studio / Suite is not compatible with this device.",
            issue: Notifier.IssuePayload(serial: Self.a1Serial, issueID: Self.flickerCode)
        )

        // Clicking "Ignore This Alert" fires onIgnoreIssue with canonical code and does not open the window.
        notifier.handleResponse(actionIdentifier: Notifier.ignoreActionIdentifier, userInfo: hmsContent.userInfo)
        XCTAssertEqual(ignored.count, 1)
        XCTAssertEqual(ignored.first?.0, Self.a1Serial)
        XCTAssertEqual(ignored.first?.1, Self.flickerCode)
        XCTAssertTrue(openedIssues.isEmpty)
        XCTAssertEqual(openedDefaultCount, 0)

        // Non-HMS print error cannot be ignored via the ignore action.
        let printErrorContent = Notifier.makeContent(
            title: "Mini: Warning",
            body: "Spaghetti detected",
            issue: Notifier.IssuePayload(serial: Self.a1Serial, issueID: "0300_8003")
        )
        notifier.handleResponse(actionIdentifier: Notifier.ignoreActionIdentifier, userInfo: printErrorContent.userInfo)
        XCTAssertEqual(ignored.count, 1)

        // Default tap on an issue notification routes to onOpenIssue.
        notifier.handleResponse(actionIdentifier: UNNotificationDefaultActionIdentifier, userInfo: hmsContent.userInfo)
        XCTAssertEqual(openedIssues.count, 1)
        XCTAssertEqual(openedIssues.first?.0, Self.a1Serial)
        XCTAssertEqual(openedIssues.first?.1, Self.flickerCode)

        // Default tap on a non-issue notification routes to onOpenDefault (.overview).
        notifier.handleResponse(actionIdentifier: UNNotificationDefaultActionIdentifier, userInfo: [:])
        XCTAssertEqual(openedDefaultCount, 1)

        // Dismissing a notification triggers no callback.
        notifier.handleResponse(actionIdentifier: UNNotificationDismissActionIdentifier, userInfo: hmsContent.userInfo)
        XCTAssertEqual(ignored.count, 1)
        XCTAssertEqual(openedIssues.count, 1)
        XCTAssertEqual(openedDefaultCount, 1)
    }

    func testSmartTapNavigationOpensOverviewWhileActiveAndActivityOnceCleared() {
        let flicker = PrinterIssue(id: Self.flickerCode, severity: .fatal, message: "Incompatible Studio", wikiURL: nil)
        let other = PrinterIssue(id: Self.filamentCode, severity: .serious, message: "Filament ran out", wikiURL: nil)

        // Still active on the printer -> Overview (live alert banner).
        XCTAssertEqual(
            IssueNotificationPolicy.tapDestination(issueID: Self.flickerCode, activeIssues: [flicker]),
            .overview
        )
        XCTAssertEqual(
            IssueNotificationPolicy.tapDestination(issueID: "hms_0500_0500_0001_0031", activeIssues: [other, flicker]),
            .overview
        )

        // Transient 2-second alert already vanished -> Activity (row + Ignore button).
        XCTAssertEqual(
            IssueNotificationPolicy.tapDestination(issueID: Self.flickerCode, activeIssues: []),
            .activity
        )
        XCTAssertEqual(
            IssueNotificationPolicy.tapDestination(issueID: Self.flickerCode, activeIssues: [other]),
            .activity
        )
        XCTAssertEqual(
            IssueNotificationPolicy.tapDestination(issueID: Self.flickerCode, activeIssues: nil),
            .activity
        )
    }
}
