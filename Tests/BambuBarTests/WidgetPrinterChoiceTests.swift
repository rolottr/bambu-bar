import XCTest

/// Which printer a widget shows (item #112: with an X2D and a P2S, both widgets showed the same printer). A widget
/// with a printer chosen shows that printer and no other; only one with none chosen follows the menu bar.
final class WidgetPrinterChoiceTests: XCTestCase {
    private let saved = Date(timeIntervalSince1970: 1_800_000_000)
    private let p2s = "22E8BJ600000001"
    private let x2d = "20P9AJ600000002"

    private func printer(_ serial: String, _ name: String, _ state: JobState = .idle) -> SharedSnapshot {
        var status = PrinterStatus.sample
        status.state = state
        return SharedSnapshot(serial: serial, printerName: name, model: name, link: .online, status: status, lastJob: nil,
                              savedAt: saved)
    }

    private func fleet(_ printers: [SharedSnapshot], menuBar: String?) -> SharedFleet {
        SharedFleet(printers: printers, menuBarSerial: menuBar, savedAt: saved)
    }

    func testAChosenPrinterShowsItself() {
        let both = fleet([printer(p2s, "P2S"), printer(x2d, "X2D", .printing)], menuBar: x2d)
        XCTAssertEqual(both.snapshot(for: p2s).serial, p2s)
        XCTAssertEqual(both.snapshot(for: x2d).serial, x2d)
    }

    /// The old fallback: a chosen printer missing from the file showed the menu bar's printer (here the P2S, on a
    /// widget set to the X2D).
    func testAChosenPrinterMissingFromTheFileShowsItselfOffline() {
        let onlyP2S = fleet([printer(p2s, "P2S")], menuBar: p2s)
        let shown = onlyP2S.snapshot(for: x2d, name: "Workshop X2D", model: "X2D")
        XCTAssertEqual(shown.serial, x2d)
        XCTAssertEqual(shown.printerName, "Workshop X2D")
        XCTAssertEqual(shown.model, "X2D")
        XCTAssertEqual(shown.link, .offline)
        XCTAssertNil(shown.status)
        XCTAssertEqual(shown.savedAt, saved)
    }

    /// Nothing known of the printer but its serial: the model comes from the serial's prefix.
    func testAMissingPrinterWithoutANameIsNamedAfterItsModel() {
        let shown = fleet([printer(p2s, "P2S")], menuBar: p2s).snapshot(for: x2d)
        XCTAssertEqual(shown.serial, x2d)
        XCTAssertEqual(shown.printerName, "X2D")
        XCTAssertEqual(shown.model, "X2D")
        XCTAssertEqual(shown.link, .offline)

        let unknown = fleet([], menuBar: nil).snapshot(for: "ZZZ000")
        XCTAssertEqual(unknown.printerName, "ZZZ000")
        XCTAssertEqual(unknown.link, .offline)
    }

    /// 2.0 saves serials in upper case; a widget set up before keeps the spelling it was given.
    func testSerialsMatchWithoutCase() {
        let both = fleet([printer(p2s, "P2S"), printer(x2d, "X2D")], menuBar: p2s)
        XCTAssertEqual(both.snapshot(for: x2d.lowercased()).serial, x2d)
        XCTAssertEqual(both.snapshot(for: x2d.lowercased()).link, .online)
    }

    /// Unchanged: no printer chosen follows the menu bar's printer, else the first.
    func testNoChoiceFollowsTheMenuBar() {
        let printers = [printer(p2s, "P2S"), printer(x2d, "X2D", .printing)]
        XCTAssertEqual(fleet(printers, menuBar: x2d).snapshot(for: nil).serial, x2d)
        XCTAssertEqual(fleet(printers, menuBar: p2s).snapshot(for: nil).serial, p2s)
        XCTAssertEqual(fleet(printers, menuBar: nil).snapshot(for: nil).serial, p2s)
        XCTAssertEqual(fleet(printers, menuBar: "gone").snapshot(for: nil).serial, p2s)
        XCTAssertEqual(fleet([], menuBar: nil).snapshot(for: nil).link, .unconfigured)
    }
}
