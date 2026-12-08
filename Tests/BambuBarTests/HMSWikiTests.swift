import XCTest

/// The "Wiki" link on an issue: Bambu Lab's redirect to the code's page for the printer model, carrying only the
/// serial's model prefix; print errors, which have no pages, go to the HMS index.
final class HMSWikiTests: XCTestCase {
    private func query(_ url: URL?) -> [String: String] {
        let items = url.flatMap { URLComponents(url: $0, resolvingAgainstBaseURL: false)?.queryItems } ?? []
        return Dictionary(uniqueKeysWithValues: items.map { ($0.name, $0.value ?? "") })
    }

    func testHMSCodeLinksToTheModelsPage() {
        let url = HMSCatalog.wikiURL(code: "0700210000020019", serial: "01P00A123456789")
        XCTAssertEqual(url?.host, "e.bambulab.com")
        let q = query(url)
        XCTAssertEqual(q["e"], "0700210000020019")
        XCTAssertEqual(q["d"], "01P", "only the model prefix, never the whole serial")
        XCTAssertEqual(q["s"], "device_hms")
        XCTAssertNotNil(q["lang"])
    }

    func testWithoutASerialTheModelIsLeftOut() {
        let q = query(HMSCatalog.wikiURL(code: "0501040000030002", serial: nil))
        XCTAssertEqual(q["e"], "0501040000030002")
        XCTAssertNil(q["d"])
    }

    func testPrintErrorsGoToTheIndex() {
        let url = HMSCatalog.wikiURL(code: "07008006", serial: "01P00A123456789")
        XCTAssertEqual(url?.host, "wiki.bambulab.com")
        XCTAssertTrue(url?.path.hasSuffix("/hms/home") == true)
    }

    func testAMSCodesAreTriedForEveryUnitAndSlot() {
        XCTAssertEqual(HMSCatalog.amsGeneric("0700210000020019"), "0700200000020019", "AMS A slot 2 → the shared page")
        XCTAssertEqual(HMSCatalog.amsGeneric("0701230000020001"), "0700200000020001", "AMS B slot 4 → the shared page")
        XCTAssertEqual(HMSCatalog.amsGeneric("0501040000030002"), "0501040000030002", "not an AMS code: unchanged")
    }

    func testCandidatesGoFromThisModelToAnyModel() throws {
        let url = try XCTUnwrap(HMSCatalog.wikiURL(code: "0700210000020019", serial: "22E00A000000000"))
        let tried = HMSCatalog.wikiCandidates(for: url).map { (query($0)["e"] ?? "", query($0)["d"]) }
        XCTAssertEqual(tried.map(\.0), ["0700210000020019", "0700200000020019", "0700210000020019", "0700200000020019"])
        XCTAssertEqual(tried.map(\.1), ["22E", "22E", nil, nil])
        // A code that's the same either way isn't asked twice.
        let lube = try XCTUnwrap(HMSCatalog.wikiURL(code: "0501040000030002", serial: "01P00A000000000"))
        XCTAssertEqual(HMSCatalog.wikiCandidates(for: lube).count, 2)
    }

    func testParserLinksIssuesForThePrinter() throws {
        var doc = ReportDocument()
        // HMS_0700_2100_0002_0019 and print error 0700_8006.
        _ = doc.apply(["print": ["gcode_state": "PAUSE", "hms": [["attr": 0x0700_2100, "code": 0x0002_0019]],
                                 "print_error": 0x0700_8006] as [String: Any]])
        let issues = ReportParser.status(from: doc, hms: .shared, serial: "22E00A000000000").issues
        let hms = try XCTUnwrap(issues.first { $0.id == "HMS_0700_2100_0002_0019" })
        XCTAssertEqual(query(hms.wikiURL)["d"], "22E")
        let error = try XCTUnwrap(issues.first { $0.id == "0700_8006" })
        XCTAssertEqual(error.wikiURL?.host, "wiki.bambulab.com")
    }

    func testParserSkipsCodesBambuListsWithoutText() {
        var doc = ReportDocument()
        // HMS_0503_0000_0003_0027 and _0028, which the X2D reports while it runs, and internal print error 0C00_8002,
        // next to a real code and one the catalogue doesn't know.
        _ = doc.apply(["print": ["gcode_state": "RUNNING", "print_error": 0x0C00_8002,
                                 "hms": [["attr": 0x0503_0000, "code": 0x0003_0027],
                                         ["attr": 0x0503_0000, "code": 0x0003_0028],
                                         ["attr": 0x0700_2100, "code": 0x0002_0019],
                                         ["attr": 0x0F0F_0000, "code": 0x0002_0001]]] as [String: Any]])
        let catalog = HMSCatalog(bundle: Bundle(for: Self.self))
        XCTAssertNotNil(catalog.hmsText("0700210000020019"), "the test bundle carries the catalogue")
        let ids = ReportParser.status(from: doc, hms: catalog).issues.map(\.id)
        XCTAssertEqual(Set(ids), ["HMS_0700_2100_0002_0019", "HMS_0F0F_0000_0002_0001"])
    }

    func testIgnoredCodesReadTheirText() {
        let catalog = HMSCatalog(bundle: Bundle(for: Self.self))
        XCTAssertEqual(catalog.issueText("HMS_0700_2100_0002_0019"), catalog.hmsText("0700210000020019"))
        XCTAssertEqual(catalog.issueText("0500_C011", model: "01S"), catalog.errorText("0500C011", model: "01S"))
        XCTAssertNil(catalog.issueText("HMS_0F0F_0000_0002_0001"))
    }

    func testPrintersSavedBeforeIgnoringDecode() throws {
        let old = Data(#"{"host":"10.0.0.2","serial":"01P00A000000000","name":"P1S","modelCode":"C12"}"#.utf8)
        var config = try JSONDecoder().decode(PrinterConfig.self, from: old)
        XCTAssertNil(config.ignoredIssues)
        config.ignoredIssues = ["0500_C011"]
        let again = try JSONDecoder().decode(PrinterConfig.self, from: JSONEncoder().encode(config))
        XCTAssertEqual(again.ignoredIssues, ["0500_C011"])
    }

    func testTextsFollowThePrintersModel() {
        let catalog = HMSCatalog(bundle: Bundle(for: Self.self))
        // Print error 0500_C011 has text on the P1 series and none elsewhere.
        XCTAssertEqual(catalog.errorText("0500C011", model: "00M"), "")
        XCTAssertEqual(catalog.errorText("0500C011", model: "01S")?.isEmpty, false)
        // H3C and P3C codes come from their own catalogues.
        XCTAssertEqual(catalog.hmsText("1A00080000010051", model: "32X")?.isEmpty, false)
        XCTAssertTrue(catalog.hmsText("0300020000010001", model: "331")?.contains("Nozzle 1") == true)
        var doc = ReportDocument()
        _ = doc.apply(["print": ["gcode_state": "RUNNING", "print_error": 0x0500_C011] as [String: Any]])
        XCTAssertEqual(ReportParser.status(from: doc, hms: catalog, serial: "01S00A000000000").issues.map(\.id), ["0500_C011"])
        XCTAssertEqual(ReportParser.status(from: doc, hms: catalog, serial: "00M00A000000000").issues, [])
    }
}
