import Foundation
import UserNotifications
import XCTest

final class IssueNotificationTests: XCTestCase {

    private static let a1Serial = "039F00000000008"
    private static let p2sSerial = "22E00A000000001"
    private static let flickerCode = "HMS_0500_0500_0001_0031"
    private static let filamentCode = "HMS_0700_2300_0002_0001"

    private struct PostedNotification: Equatable {
        let title: String
        let body: String
        let id: String
        let issue: Notifier.IssuePayload?
    }

    private final class TestClock: @unchecked Sendable {
        var now: Date
        init(_ now: Date = Date(timeIntervalSince1970: 1_800_000_000)) { self.now = now }
    }

    @MainActor
    private struct StoreHarness {
        let store: PrinterStore
        let notifier: Notifier
        let clock: TestClock
        let defaults: UserDefaults
        let suiteName: String
        let posts: () -> [PostedNotification]
        let openedSections: () -> [IssueNotificationPolicy.TapDestination]
        let clearPosts: () -> Void
        let clearOpenedSections: () -> Void

        func cleanup() {
            defaults.removePersistentDomain(forName: suiteName)
        }
    }

    @MainActor
    private func makeHarness() -> StoreHarness {
        let suiteName = "dev.rolottr.BambuBar.issueTests.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suiteName)!
        let clock = TestClock()
        let notifier = Notifier()
        var recordedPosts: [PostedNotification] = []
        var recordedSections: [IssueNotificationPolicy.TapDestination] = []
        notifier.onPost = { title, body, id, issue in
            recordedPosts.append(PostedNotification(title: title, body: body, id: id, issue: issue))
        }
        let store = PrinterStore(defaults: defaults, notifier: notifier, now: { clock.now }, persistsState: false)
        store.onOpenSection = { recordedSections.append($0) }
        return StoreHarness(
            store: store,
            notifier: notifier,
            clock: clock,
            defaults: defaults,
            suiteName: suiteName,
            posts: { recordedPosts },
            openedSections: { recordedSections },
            clearPosts: { recordedPosts.removeAll() },
            clearOpenedSections: { recordedSections.removeAll() }
        )
    }

    private func makeCatalog() -> HMSCatalog {
        HMSCatalog(bundle: Bundle(for: Self.self))
    }

    private func parseA1Status(hms: [[String: Any]]) -> PrinterStatus {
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

    private func printingStatus(progress: Int, issues: [PrinterIssue] = []) -> PrinterStatus {
        PrinterStatus(
            state: .printing,
            stageID: 0,
            jobName: "Benchy",
            progress: progress,
            remainingMinutes: 100 - progress,
            layer: progress,
            totalLayers: 100,
            issues: issues,
            taskID: "42"
        )
    }

    // MARK: - Real PrinterStore Wiring: Flicker Cooldown & Activity Recording

    @MainActor
    func testPrinterStoreThrottlesFlickeringHMS0500050000010031WhileRecordingEveryActivityEvent() {
        let h = makeHarness()
        defer { h.cleanup() }

        let a1 = h.store.addSessionForTests(
            PrinterConfig(host: "127.0.0.1:1", serial: Self.a1Serial, name: "A1 Desk", modelCode: "N2S")
        )
        let clearStatus = parseA1Status(hms: [])
        let flashStatus = parseA1Status(hms: [["attr": 0x05000500, "code": 0x00010031]])

        // Verify real Bambu HMS catalog parsing for Issue #27.
        XCTAssertEqual(flashStatus.issues.map(\.id), [Self.flickerCode])
        XCTAssertEqual(flashStatus.issues.first?.severity, .fatal)
        XCTAssertTrue(
            flashStatus.issues.first?.message.contains("Studio / Suite is not compatible") == true,
            "Unexpected HMS catalog text: \(flashStatus.issues.first?.message ?? "<nil>")"
        )

        // Baseline report without issues.
        a1.showStatusForTests(clearStatus)
        XCTAssertTrue(h.posts().isEmpty)

        // Flash 1 at t=0 -> notifies once with canonical HMS IssuePayload, shows active banner, logs to Activity.
        a1.showStatusForTests(flashStatus)
        XCTAssertEqual(a1.status?.issues.map(\.id), [Self.flickerCode])
        XCTAssertEqual(h.posts().count, 1)
        let firstPost = h.posts()[0]
        XCTAssertEqual(firstPost.id, "\(Self.flickerCode).\(Self.a1Serial)")
        XCTAssertEqual(firstPost.issue, Notifier.IssuePayload(serial: Self.a1Serial, issueID: Self.flickerCode))
        let content = Notifier.makeContent(title: firstPost.title, body: firstPost.body, issue: firstPost.issue)
        XCTAssertEqual(content.subtitle, Self.flickerCode)
        XCTAssertEqual(content.categoryIdentifier, Notifier.hmsIssueCategoryIdentifier)

        // 3 more 2-second flashes every 20 seconds -> all throttled within 6h, while Activity records every flash & clear.
        for _ in 0..<3 {
            h.clock.now = h.clock.now.addingTimeInterval(2)
            a1.showStatusForTests(clearStatus)
            XCTAssertTrue(a1.status?.issues.isEmpty == true)

            h.clock.now = h.clock.now.addingTimeInterval(18)
            a1.showStatusForTests(flashStatus)
            XCTAssertEqual(a1.status?.issues.map(\.id), [Self.flickerCode])
        }

        XCTAssertEqual(h.posts().count, 1)
        let issueEntries = h.store.activity.allEntries.filter { $0.category == .issue }
        XCTAssertEqual(issueEntries.filter { $0.summary.hasPrefix("\(Self.flickerCode):") }.count, 4)
        XCTAssertEqual(issueEntries.filter { $0.summary == "Cleared \(Self.flickerCode)" }.count, 3)

        // Clear flash 4 after 2 seconds (transient, < 60s), then advance to 5h 59m 59s -> still throttled.
        h.clock.now = h.clock.now.addingTimeInterval(2)
        a1.showStatusForTests(clearStatus)
        h.clock.now = Date(timeIntervalSince1970: 1_800_000_000 + 6 * 3600 - 1)
        a1.showStatusForTests(flashStatus)
        XCTAssertEqual(h.posts().count, 1)

        // Clear after 1s and re-raise at exactly 6h 00m 00s after flash 1 -> recurring unignored issue notifies once again.
        h.clock.now = Date(timeIntervalSince1970: 1_800_000_000 + 6 * 3600)
        a1.showStatusForTests(clearStatus)
        a1.showStatusForTests(flashStatus)
        XCTAssertEqual(h.posts().count, 2)
    }

    // MARK: - Transient vs Sustained Faults & 60-Second Boundary

    @MainActor
    func testPrinterStoreClearsCooldownAfterSustainedFaultWhileTransientFlickerStaysMuted() {
        let h = makeHarness()
        defer { h.cleanup() }

        let p2s = h.store.addSessionForTests(
            PrinterConfig(host: "127.0.0.1:1", serial: Self.p2sSerial, name: "Workshop", modelCode: "N7")
        )
        let flicker = PrinterIssue(id: Self.flickerCode, severity: .fatal, message: "Incompatible Studio", wikiURL: nil)
        let filament = PrinterIssue(id: Self.filamentCode, severity: .serious, message: "Out of filament", wikiURL: nil)
        let boundary = PrinterIssue(id: "HMS_0300_0100_0001_0001", severity: .serious, message: "Boundary fault", wikiURL: nil)

        // Baseline.
        p2s.showStatusForTests(printingStatus(progress: 10))

        // 1. Transient flicker: raise -> clear after 2s -> raise 30s later -> suppressed (1 post total).
        p2s.showStatusForTests(printingStatus(progress: 11, issues: [flicker]))
        XCTAssertEqual(h.posts().count, 1)
        h.clock.now = h.clock.now.addingTimeInterval(2)
        p2s.showStatusForTests(printingStatus(progress: 12))
        h.clock.now = h.clock.now.addingTimeInterval(30)
        p2s.showStatusForTests(printingStatus(progress: 13, issues: [flicker]))
        XCTAssertEqual(h.posts().count, 1)
        h.clock.now = h.clock.now.addingTimeInterval(2)
        p2s.showStatusForTests(printingStatus(progress: 14))

        // 2. Sustained fault (e.g. filament runout): active for 90s (>= 60s), cleared, recurs 10m later -> notifies again!
        p2s.showStatusForTests(printingStatus(progress: 15, issues: [filament]))
        XCTAssertEqual(h.posts().count, 2)
        h.clock.now = h.clock.now.addingTimeInterval(30)
        p2s.showStatusForTests(printingStatus(progress: 15, issues: [filament])) // still active; must not reset raisedAt
        h.clock.now = h.clock.now.addingTimeInterval(60) // total active = 90s
        p2s.showStatusForTests(printingStatus(progress: 16))
        h.clock.now = h.clock.now.addingTimeInterval(600)
        p2s.showStatusForTests(printingStatus(progress: 17, issues: [filament]))
        XCTAssertEqual(h.posts().count, 3)
        p2s.showStatusForTests(printingStatus(progress: 18))

        // 3. Exact 60s boundary: clear at 59s keeps cooldown armed; clear at exactly 60s resets cooldown.
        p2s.showStatusForTests(printingStatus(progress: 19, issues: [boundary]))
        XCTAssertEqual(h.posts().count, 4)
        h.clock.now = h.clock.now.addingTimeInterval(59)
        p2s.showStatusForTests(printingStatus(progress: 20))
        h.clock.now = h.clock.now.addingTimeInterval(10)
        p2s.showStatusForTests(printingStatus(progress: 21, issues: [boundary]))
        XCTAssertEqual(h.posts().count, 4)

        h.clock.now = h.clock.now.addingTimeInterval(60)
        p2s.showStatusForTests(printingStatus(progress: 22))
        h.clock.now = h.clock.now.addingTimeInterval(10)
        p2s.showStatusForTests(printingStatus(progress: 23, issues: [boundary]))
        XCTAssertEqual(h.posts().count, 5)
    }

    // MARK: - Non-Shadowing & Per-Printer / Per-Code Scoping

    @MainActor
    func testPrinterStoreCooledDownFlickerNeverShadowsNewFaultAndScopesByPrinterAndCode() {
        let h = makeHarness()
        defer { h.cleanup() }

        let a1 = h.store.addSessionForTests(
            PrinterConfig(host: "127.0.0.1:1", serial: Self.a1Serial, name: "A1 Desk", modelCode: "N2S")
        )
        let p2s = h.store.addSessionForTests(
            PrinterConfig(host: "127.0.0.1:1", serial: Self.p2sSerial, name: "P2S Shop", modelCode: "N7")
        )

        let flicker = PrinterIssue(id: Self.flickerCode, severity: .fatal, message: "Incompatible Studio", wikiURL: nil)
        let filament = PrinterIssue(id: Self.filamentCode, severity: .serious, message: "Out of filament", wikiURL: nil)
        let printError = PrinterIssue(id: "0300_8003", severity: .serious, message: "Spaghetti detected", wikiURL: nil)
        let notice = PrinterIssue(id: "HMS_0300_0100_0003_0001", severity: .common, message: "Common notice", wikiURL: nil)

        a1.showStatusForTests(printingStatus(progress: 10))
        p2s.showStatusForTests(printingStatus(progress: 10))

        // Put HMS_0500_0500_0001_0031 on cooldown on A1.
        a1.showStatusForTests(printingStatus(progress: 11, issues: [flicker]))
        XCTAssertEqual(h.posts().count, 1)
        h.clock.now = h.clock.now.addingTimeInterval(2)
        a1.showStatusForTests(printingStatus(progress: 12))

        // Both the cooled-down fatal flicker AND a brand-new serious filament fault arrive in the same report.
        // Flicker is sorted first (.fatal < .serious) and MUST NOT shadow the new fault.
        h.clock.now = h.clock.now.addingTimeInterval(18)
        a1.showStatusForTests(printingStatus(progress: 13, issues: [flicker, filament]))
        XCTAssertEqual(h.posts().count, 2)
        XCTAssertEqual(h.posts()[1].id, "\(Self.filamentCode).\(Self.a1Serial)")

        // Same flickering code on a different printer (P2S) notifies immediately.
        p2s.showStatusForTests(printingStatus(progress: 11, issues: [flicker]))
        XCTAssertEqual(h.posts().count, 3)
        XCTAssertEqual(h.posts()[2].id, "\(Self.flickerCode).\(Self.p2sSerial)")

        // Non-HMS print error notifies immediately, then throttles transient repeats; common notice never notifies.
        a1.showStatusForTests(printingStatus(progress: 14, issues: [printError, notice]))
        XCTAssertEqual(h.posts().count, 4)
        XCTAssertEqual(h.posts()[3].id, "0300_8003.\(Self.a1Serial)")
        h.clock.now = h.clock.now.addingTimeInterval(2)
        a1.showStatusForTests(printingStatus(progress: 15))
        h.clock.now = h.clock.now.addingTimeInterval(18)
        a1.showStatusForTests(printingStatus(progress: 16, issues: [printError, notice]))
        XCTAssertEqual(h.posts().count, 4)
    }

    // MARK: - Ignore Action, Unignore / Forget Reset, Disabled Guard & Smart Navigation

    @MainActor
    func testPrinterStoreBannerIgnoreActionUnignoreForgetAndDisabledNotifications() {
        let h = makeHarness()
        defer { h.cleanup() }

        h.store.notifyFailed = false
        h.store.notifyPaused = false
        let a1 = h.store.addSessionForTests(
            PrinterConfig(host: "127.0.0.1:1", serial: Self.a1Serial, name: "A1 Desk", modelCode: "N2S")
        )
        let p2s = h.store.addSessionForTests(
            PrinterConfig(host: "127.0.0.1:1", serial: Self.p2sSerial, name: "P2S Shop", modelCode: "N7")
        )
        let flicker = PrinterIssue(id: Self.flickerCode, severity: .fatal, message: "Incompatible Studio", wikiURL: nil)

        // Notifications disabled: flash does not post AND does not stamp cooldown.
        a1.showStatusForTests(printingStatus(progress: 10))
        a1.showStatusForTests(printingStatus(progress: 11, issues: [flicker]))
        XCTAssertTrue(h.posts().isEmpty)
        h.clock.now = h.clock.now.addingTimeInterval(2)
        a1.showStatusForTests(printingStatus(progress: 12))

        // Re-enable notifications: next flash notifies right away.
        h.store.notifyFailed = true
        h.clock.now = h.clock.now.addingTimeInterval(18)
        a1.showStatusForTests(printingStatus(progress: 13, issues: [flicker]))
        XCTAssertEqual(h.posts().count, 1)

        // Trigger the macOS banner "Ignore This Alert" action after the 2s alert has already cleared.
        h.clock.now = h.clock.now.addingTimeInterval(2)
        a1.showStatusForTests(printingStatus(progress: 14))
        let hmsContent = Notifier.makeContent(
            title: h.posts()[0].title,
            body: h.posts()[0].body,
            issue: h.posts()[0].issue
        )
        h.notifier.handleResponse(actionIdentifier: Notifier.ignoreActionIdentifier, userInfo: hmsContent.userInfo)
        XCTAssertEqual(a1.config.ignoredIssues, [Self.flickerCode])
        XCTAssertTrue(h.openedSections().isEmpty)

        // Subsequent flashes while ignored produce zero Activity entries, zero active banners, and zero notifications.
        let activityBefore = h.store.activity.allEntries.count
        h.clock.now = h.clock.now.addingTimeInterval(18)
        a1.showStatusForTests(printingStatus(progress: 15, issues: [flicker]))
        XCTAssertTrue(a1.status?.issues.isEmpty == true)
        XCTAssertEqual(h.store.activity.allEntries.count, activityBefore)
        XCTAssertEqual(h.posts().count, 1)

        // Unignoring via alternate format clears the cooldown so the next flash notifies immediately.
        h.store.unignore("0500-0500-0001-0031", for: Self.a1Serial)
        XCTAssertNil(a1.config.ignoredIssues)
        h.clock.now = h.clock.now.addingTimeInterval(2)
        a1.showStatusForTests(printingStatus(progress: 16))
        h.clock.now = h.clock.now.addingTimeInterval(18)
        a1.showStatusForTests(printingStatus(progress: 17, issues: [flicker]))
        XCTAssertEqual(h.posts().count, 2)

        // Put P2S on cooldown too, then forget A1: only A1's cooldown resets when re-added; P2S stays throttled.
        p2s.showStatusForTests(printingStatus(progress: 10))
        p2s.showStatusForTests(printingStatus(progress: 11, issues: [flicker]))
        XCTAssertEqual(h.posts().count, 3)
        h.clock.now = h.clock.now.addingTimeInterval(2)
        p2s.showStatusForTests(printingStatus(progress: 12))

        h.store.forget(Self.a1Serial)
        let a1Readded = h.store.addSessionForTests(
            PrinterConfig(host: "127.0.0.1:1", serial: Self.a1Serial, name: "A1 Desk", modelCode: "N2S")
        )
        a1Readded.showStatusForTests(printingStatus(progress: 18))
        h.clock.now = h.clock.now.addingTimeInterval(18)
        a1Readded.showStatusForTests(printingStatus(progress: 19, issues: [flicker]))
        XCTAssertEqual(h.posts().count, 4)

        p2s.showStatusForTests(printingStatus(progress: 13, issues: [flicker]))
        XCTAssertEqual(h.posts().count, 4)
    }

    @MainActor
    func testPrinterStoreSmartTapNavigationAndNotifierContentContracts() {
        let h = makeHarness()
        defer { h.cleanup() }

        let a1 = h.store.addSessionForTests(
            PrinterConfig(host: "127.0.0.1:1", serial: Self.a1Serial, name: "A1 Desk", modelCode: "N2S")
        )
        let p2s = h.store.addSessionForTests(
            PrinterConfig(host: "127.0.0.1:1", serial: Self.p2sSerial, name: "P2S Shop", modelCode: "N7")
        )
        h.store.select(Self.p2sSerial)

        let flicker = PrinterIssue(id: Self.flickerCode, severity: .fatal, message: "Incompatible Studio", wikiURL: nil)
        a1.showStatusForTests(printingStatus(progress: 10))
        a1.showStatusForTests(printingStatus(progress: 11, issues: [flicker]))

        // Verify category + content contracts.
        let category = Notifier.makeHMSIssueCategory()
        XCTAssertEqual(category.identifier, Notifier.hmsIssueCategoryIdentifier)
        XCTAssertEqual(category.actions.map(\.identifier), [Notifier.ignoreActionIdentifier])
        XCTAssertEqual(category.actions.first?.options, [])

        let hmsContent = Notifier.makeContent(
            title: h.posts()[0].title,
            body: h.posts()[0].body,
            issue: h.posts()[0].issue
        )
        XCTAssertEqual(hmsContent.subtitle, Self.flickerCode)
        XCTAssertEqual(hmsContent.categoryIdentifier, Notifier.hmsIssueCategoryIdentifier)

        let printErrorContent = Notifier.makeContent(
            title: "Mini: Warning",
            body: "Spaghetti detected",
            issue: Notifier.IssuePayload(serial: Self.a1Serial, issueID: "0300_8003")
        )
        XCTAssertEqual(printErrorContent.subtitle, "")
        XCTAssertEqual(printErrorContent.categoryIdentifier, "")
        XCTAssertNil(printErrorContent.userInfo[Notifier.hmsCodeUserInfoKey])

        let finishedContent = Notifier.makeContent(title: "Print finished", body: "Benchy finished.")
        XCTAssertEqual(finishedContent.subtitle, "")
        XCTAssertEqual(finishedContent.categoryIdentifier, "")
        XCTAssertTrue(finishedContent.userInfo.isEmpty)

        // Tap HMS banner while issue is still active -> selects A1 and opens .overview.
        h.notifier.handleResponse(actionIdentifier: UNNotificationDefaultActionIdentifier, userInfo: hmsContent.userInfo)
        XCTAssertEqual(h.store.selectedSerial, Self.a1Serial)
        XCTAssertEqual(h.openedSections(), [.overview])

        // Transient 2s alert clears -> tapping banner selects A1 and opens .activity.
        h.store.select(Self.p2sSerial)
        h.clock.now = h.clock.now.addingTimeInterval(2)
        a1.showStatusForTests(printingStatus(progress: 12))
        h.notifier.handleResponse(actionIdentifier: UNNotificationDefaultActionIdentifier, userInfo: hmsContent.userInfo)
        XCTAssertEqual(h.store.selectedSerial, Self.a1Serial)
        XCTAssertEqual(h.openedSections(), [.overview, .activity])

        // Tap non-issue notification -> opens .overview.
        h.notifier.handleResponse(actionIdentifier: UNNotificationDefaultActionIdentifier, userInfo: finishedContent.userInfo)
        XCTAssertEqual(h.openedSections(), [.overview, .activity, .overview])

        // Dismiss action and non-HMS ignore action are ignored without side effects.
        h.notifier.handleResponse(actionIdentifier: UNNotificationDismissActionIdentifier, userInfo: hmsContent.userInfo)
        h.notifier.handleResponse(actionIdentifier: Notifier.ignoreActionIdentifier, userInfo: printErrorContent.userInfo)
        XCTAssertEqual(h.openedSections(), [.overview, .activity, .overview])
        XCTAssertNil(a1.config.ignoredIssues)
        XCTAssertNotNil(p2s)
    }
}
