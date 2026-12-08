import Foundation
import XCTest

final class MenuBarSessionTests: XCTestCase {

    @MainActor
    private func makeStore() -> (store: PrinterStore, cleanup: () -> Void) {
        let suiteName = "dev.rolottr.BambuBar.menuBarSessionTests.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suiteName)!
        let store = PrinterStore(defaults: defaults, notifier: Notifier(), persistsState: false)
        return (store, { defaults.removePersistentDomain(forName: suiteName) })
    }

    @MainActor
    private func makeOnline(_ session: PrinterSession, status: PrinterStatus) {
        session.showPhaseForTests(.online)
        session.showStatusForTests(status)
    }

    @MainActor
    func testAutomaticMenuBarPrefersSoonestFinishAndUrgency() {
        let (store, cleanup) = makeStore()
        defer { cleanup() }

        let s1 = store.addSessionForTests(PrinterConfig(host: "127.0.0.1:1", serial: "22E00A000000001", name: "Alpha", modelCode: "N7"))
        let s2 = store.addSessionForTests(PrinterConfig(host: "127.0.0.1:1", serial: "22E00A000000002", name: "Beta", modelCode: "N7"))
        let s3 = store.addSessionForTests(PrinterConfig(host: "127.0.0.1:1", serial: "22E00A000000003", name: "Gamma", modelCode: "N7"))

        // Soonest finish beats higher percentage (20% / 15m beats 90% / 60m).
        makeOnline(s1, status: PrinterStatus(state: .printing, jobName: "Long", progress: 90, remainingMinutes: 60))
        makeOnline(s2, status: PrinterStatus(state: .printing, jobName: "Quick", progress: 20, remainingMinutes: 15))
        makeOnline(s3, status: PrinterStatus(state: .idle))
        XCTAssertEqual(store.menuBarSession?.id, s2.id)

        // Preparing with 0m remaining does NOT beat Printing with known remaining time.
        makeOnline(s3, status: PrinterStatus(state: .preparing, jobName: "Prep", progress: 0, remainingMinutes: 0))
        XCTAssertEqual(store.menuBarSession?.id, s2.id)

        // Printing at 99% with 0m remaining (<1m left) beats Printing with 15m left.
        makeOnline(s1, status: PrinterStatus(state: .printing, jobName: "AlmostDone", progress: 99, remainingMinutes: 0))
        XCTAssertEqual(store.menuBarSession?.id, s1.id)

        // Printing with unknown 0m (<99%) beats Preparing with 0m.
        makeOnline(s1, status: PrinterStatus(state: .printing, jobName: "Estimating", progress: 10, remainingMinutes: 0))
        makeOnline(s2, status: PrinterStatus(state: .finished, jobName: "Done", progress: 100))
        makeOnline(s3, status: PrinterStatus(state: .preparing, jobName: "Prep", progress: 0, remainingMinutes: 0))
        XCTAssertEqual(store.menuBarSession?.id, s1.id)

        // Tier 4 urgency overrides Tier 3: Paused beats Printing with 1m left.
        makeOnline(s1, status: PrinterStatus(state: .printing, jobName: "OneMin", progress: 98, remainingMinutes: 1))
        makeOnline(s2, status: PrinterStatus(state: .paused, jobName: "PausedJob", progress: 40, remainingMinutes: 120))
        XCTAssertEqual(store.menuBarSession?.id, s2.id)

        // Within Tier 4: Serious issue beats Paused; Fatal beats Serious.
        makeOnline(s3, status: PrinterStatus(
            state: .printing, jobName: "WarnJob", progress: 50, remainingMinutes: 90,
            issues: [PrinterIssue(id: "HMS_0700_2300_0002_0001", severity: .serious, message: "Warning")]
        ))
        XCTAssertEqual(store.menuBarSession?.id, s3.id)
        makeOnline(s1, status: PrinterStatus(
            state: .printing, jobName: "FatalJob", progress: 50, remainingMinutes: 95,
            issues: [PrinterIssue(id: "0300_4006", severity: .fatal, message: "Fatal")]
        ))
        XCTAssertEqual(store.menuBarSession?.id, s1.id)

        // Tie stability: when two printing printers tie on remaining minutes, current wins.
        makeOnline(s1, status: PrinterStatus(state: .printing, jobName: "Tie1", progress: 50, remainingMinutes: 30))
        makeOnline(s2, status: PrinterStatus(state: .printing, jobName: "Tie2", progress: 50, remainingMinutes: 30))
        makeOnline(s3, status: PrinterStatus(state: .idle))
        store.select(s2.id)
        XCTAssertEqual(store.menuBarSession?.id, s2.id)
        store.select(s1.id)
        XCTAssertEqual(store.menuBarSession?.id, s1.id)
        store.select(s3.id)
        XCTAssertEqual(store.menuBarSession?.id, s1.id)

        // Explicit menuBarSerial override always wins.
        store.menuBarSerial = s3.id
        XCTAssertEqual(store.menuBarSession?.id, s3.id)
    }
}
