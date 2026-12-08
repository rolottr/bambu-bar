import XCTest

/// Every Bambu Lab model's report, as the mock fleet sends it (shared/ModelReports, written by
/// `python3 shared/scripts/fleet/fleet.py --dump shared/ModelReports`), through the app's parser and the
/// model's capabilities: the app shows what the printer has and nothing it doesn't, placeholders included (a P1S
/// sends a chamber temperature of 5 without a sensor; an A1 sends "0" for fans it doesn't have).
final class ModelReportTests: XCTestCase {
    /// The repository's shared/ folder, three levels up from this file (Tests/BambuBarTests/ModelReportTests.swift).
    private static let shared = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
        .deletingLastPathComponent().appendingPathComponent("shared")
    private static let folder = shared.appendingPathComponent("ModelReports")

    private func reports() throws -> [(model: PrinterModel, status: PrinterStatus, print: [String: Any])] {
        let files = try FileManager.default.contentsOfDirectory(at: Self.folder, includingPropertiesForKeys: nil)
            .filter { $0.pathExtension == "json" }
        XCTAssertFalse(files.isEmpty, "no reports in \(Self.folder.path)")
        return try files.sorted { $0.path < $1.path }.map { file in
            let json = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? [String: Any])
            let code = try XCTUnwrap(json["model"] as? String)
            let serial = try XCTUnwrap(json["serial"] as? String)
            let model = try XCTUnwrap(PrinterModel.find(code: code, serial: serial), "\(code) isn't in PrinterModel.all")
            XCTAssertEqual(model.code, code, "\(serial) found as \(model.name)")
            var doc = ReportDocument()
            doc.apply(["print": try XCTUnwrap(json["print"] as? [String: Any])])
            var status = ReportParser.status(from: doc, hms: .shared)
            status.fit(to: model)
            return (model, status, doc.print)
        }
    }

    func testEveryModelHasAReport() throws {
        let covered = Set(try reports().map(\.model.code))
        XCTAssertEqual(covered, Set(PrinterModel.all.map(\.code)), "a model without a fleet printer, or the other way round")
    }

    func testOnlyWhatTheModelHasShows() throws {
        for (model, s, _) in try reports() {
            let name = model.name
            XCTAssertEqual(s.chamber != nil, model.hasChamberSensor, "\(name): chamber temperature")
            XCTAssertEqual(s.chamberTarget != nil, model.chamberHeaterMax != nil, "\(name): chamber heater target")
            XCTAssertEqual(s.auxFan != nil, model.hasAuxFan, "\(name): aux fan")
            XCTAssertEqual(s.exhaustFan != nil, model.hasChamberFan, "\(name): chamber fan")
            XCTAssertNotNil(s.partFan, "\(name): part cooling fan")
            XCTAssertEqual(s.chamberLightOn != nil, model.hasChamberLight, "\(name): chamber light")
            XCTAssertEqual(s.secondNozzle != nil, model.nozzleCount == 2, "\(name): second nozzle")
            if !model.isEnclosed { XCTAssertNil(s.doorOpen, "\(name): door on an open printer") }
            for unit in s.ams where unit.kind == .lite {
                XCTAssertNil(unit.humidity, "\(name): AMS Lite humidity")
                XCTAssertNil(unit.humidityLevel, "\(name): AMS Lite humidity level")
                XCTAssertNil(unit.temperature, "\(name): AMS Lite temperature")
            }
            XCTAssertNotNil(s.externalSpool, "\(name): external spool (vt_tray or vir_slot)")
            XCTAssertGreaterThan(s.nozzle.target, 0, "\(name): printing nozzle target")
        }
    }

    /// Each model's `lights_report`, from the real reports: two chamber bars on the H2 series, one chamber bar
    /// plus the toolhead light on X1, P2S, X2D and H3C, and a single `chamber_light` on P1 and the A series.
    /// Each bar is its own switch. The toolhead (`work_light`) is not one of them.
    func testChamberLightsMatchThePrinter() throws {
        let twoBars = ["chamber_light", "work_light", "chamber_light2"]
        let withToolhead = ["chamber_light", "work_light"]
        let chamberOnly = ["chamber_light"]
        let expected = [
            "O1C": twoBars, "O1D": twoBars, "O1E": twoBars, "O1S": twoBars,
            "BL-P001": withToolhead, "BL-P002": withToolhead, "C13": withToolhead,
            "N6": withToolhead, "N7": withToolhead, "N10": withToolhead, "N11": withToolhead,
            "C11": chamberOnly, "C12": chamberOnly, "N1": chamberOnly, "N2S": chamberOnly, "N9": chamberOnly,
        ]
        XCTAssertEqual(Set(expected.keys), Set(PrinterModel.all.map(\.code)))
        let twoBar: Set<String> = ["O1C", "O1D", "O1E", "O1S"]
        for (model, status, print) in try reports() {
            let nodes = (print["lights_report"] as? [[String: Any]])?.compactMap { $0["node"] as? String } ?? []
            XCTAssertEqual(nodes, expected[model.code], model.name)
            XCTAssertNotNil(status.chamberLightOn, "\(model.name): chamber_light preserved")
            XCTAssertEqual(status.chamberLight2On != nil, twoBar.contains(model.code), model.name)
        }
        var doc = ReportDocument()
        doc.apply(["print": ["lights_report": [
            ["node": "chamber_light", "mode": "off"],
            ["node": "work_light", "mode": "flashing"],
            ["node": "chamber_light2", "mode": "on"],
        ]]])
        let parsed = ReportParser.status(from: doc, hms: .shared)
        XCTAssertEqual(parsed.chamberLightOn, false)
        XCTAssertEqual(parsed.chamberLight2On, true)
    }

    /// The door shows only for printers that say they have a sensor (`fun` bit 12), as Bambu Studio checks.
    func testDoorFollowsTheSensorFlag() throws {
        for (model, s, print) in try reports() {
            let fun = (print["fun"] as? String).flatMap { UInt64($0, radix: 16) } ?? 0
            XCTAssertEqual(s.doorOpen != nil, fun & (1 << 12) != 0 && print["stat"] != nil, model.name)
        }
    }

    /// The X1E reports its chamber heater in the flat format: `chamber_temper` and `ctt`.
    func testX1EChamberTargetFromTheFlatFormat() throws {
        let x1e = try XCTUnwrap(try reports().first { $0.model.code == "C13" })
        XCTAssertNil(x1e.print["device"])
        XCTAssertNotNil(x1e.status.chamber)
        XCTAssertNotNil(x1e.status.chamberTarget)
    }

    /// A real H3C report (shared/scripts/emulator/h3c-sample.json, idle, from ha-bambulab issue 2209): its AMS 3H has
    /// nine slots and measures humidity per drying zone, nine hotends sit in its rack, nine virtual slots, five fans.
    func testRealH3CReport() throws {
        let file = Self.shared.appendingPathComponent("scripts/emulator/h3c-sample.json")
        let json = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? [String: Any])
        var doc = ReportDocument()
        doc.apply(try XCTUnwrap(json["get_version"] as? [String: Any]))
        doc.apply(try XCTUnwrap(json["pushall"] as? [String: Any]))
        var s = ReportParser.status(from: doc, hms: .shared)
        s.fit(to: PrinterModel.find(code: "N10"))

        XCTAssertEqual(s.ams.count, 1)
        let unit = try XCTUnwrap(s.ams.first)
        XCTAssertEqual(unit.kind, .ams3h)
        XCTAssertEqual(unit.title, "AMS 3H")
        XCTAssertEqual(unit.spools.map(\.slot), Array(0...8))
        XCTAssertFalse(unit.spools.contains(where: \.isLoaded), "every slot is empty in this report")
        XCTAssertTrue(Set(unit.spools.map(\.id)).isDisjoint(with: [Spool.externalID] + Array(0..<16) + Array(128..<136)))
        // The dampest of its two zones: 46 %, level 1 of Bambu Studio's 5 (wettest) shown as 5, at 25.2 °C.
        XCTAssertEqual(unit.humidity, 46)
        XCTAssertEqual(unit.humidityLevel, 5)
        XCTAssertEqual(unit.temperature, 25.2)

        XCTAssertEqual(s.chamber, 22)
        XCTAssertEqual(s.doorOpen, false)
        XCTAssertEqual(s.chamberLightOn, false)
        XCTAssertEqual(s.nozzleType, "HS01")
        XCTAssertEqual(s.nozzleDiameter, 0.4)
        XCTAssertNil(s.secondNozzle)
        for (name, fan) in [("part", s.partFan), ("right aux", s.auxFan), ("left aux", s.leftAuxFan),
                            ("exhaust", s.exhaustFan), ("chamber", s.circulationFan)] {
            XCTAssertEqual(fan, 0, name)
        }
        let external = try XCTUnwrap(s.externalSpool)
        XCTAssertFalse(external.isLoaded)
        XCTAssertNil(s.activeSpoolID)
    }

    /// The fleet's H3C, printing from the AMS 3H's first slot: the slot comes from the extruder's `snow`
    /// (unit 32 << 8 | slot), the loaded slots from `tray_exist_bits` bits 28 and up.
    func testH3CPrintingFromTheAMS3H() throws {
        let h3c = try XCTUnwrap(try reports().first { $0.status.ams.first?.kind == .ams3h }).status
        let unit = try XCTUnwrap(h3c.ams.first)
        XCTAssertEqual(unit.spools.filter(\.isLoaded).map(\.slot), [0, 1, 2, 3])
        let active = try XCTUnwrap(h3c.activeSpool)
        XCTAssertEqual(active.slot, 0)
        XCTAssertEqual(active.material, "ABS")
        XCTAssertNotNil(h3c.leftAuxFan)
        XCTAssertNotNil(h3c.circulationFan)
    }

    /// The fleet's P3C with its 7-slot AMS 3P (reconstructed from Bambu Studio's N11 profile): type 7, its slots
    /// at `tray_exist_bits` 37 and up, numbered 1–7, per-zone ambient humidity/temperature, four fans (including
    /// left aux, no separate chamber circulation fan), and no chamber heater target.
    func testP3CWithTheAMS3P() throws {
        let p3cReports = try reports().filter { $0.model.code == "N11" }
        let p3c = try XCTUnwrap(p3cReports.first { $0.status.ams.first?.dryingMinutesLeft == 0 }).status
        let unit = try XCTUnwrap(p3c.ams.first)
        XCTAssertEqual(unit.kind, .ams3p)
        XCTAssertEqual(unit.title, "AMS 3P")
        XCTAssertEqual(unit.spools.filter(\.isLoaded).map(\.slot), [0, 2, 3, 5, 6])
        XCTAssertEqual(unit.spools.map(\.label), (1...7).map(String.init))
        XCTAssertEqual(unit.spools.map(\.slotName), (1...7).map { "Slot \($0)" })
        XCTAssertEqual(PrinterModel.find(code: "N11")?.filamentSystemsText, "AMS 3P, AMS, AMS 2 Pro, AMS HT")
        XCTAssertEqual(unit.humidity, 38)
        XCTAssertEqual(unit.humidityLevel, 4)
        XCTAssertEqual(unit.temperature, 25.4)
        XCTAssertEqual(unit.dryingMinutesLeft, 0)
        XCTAssertNotNil(p3c.leftAuxFan)
        XCTAssertNil(p3c.circulationFan)
        XCTAssertNotNil(p3c.chamber)
        XCTAssertNil(p3c.chamberTarget)
        let active = try XCTUnwrap(p3c.activeSpool)
        XCTAssertEqual(active.slot, 2)
        XCTAssertEqual(active.material, "PETG")
    }

    /// The fleet's P3C with the optional HT drying module (`device.ht`, Bambu Studio's DevDryer.cpp): reports drying
    /// time left and the dryer's active temperature and humidity on the AMS 3P unit.
    func testP3CWithHTDryerModule() throws {
        let p3c = try XCTUnwrap(try reports().first { $0.model.code == "N11" && ($0.status.ams.first?.dryingMinutesLeft ?? 0) > 0 }).status
        let unit = try XCTUnwrap(p3c.ams.first)
        XCTAssertEqual(unit.kind, .ams3p)
        XCTAssertEqual(unit.title, "AMS 3P")
        XCTAssertEqual(unit.dryingMinutesLeft, 185)
        XCTAssertEqual(unit.temperature, 65.0)
        XCTAssertEqual(unit.humidity, 18)
        XCTAssertEqual(unit.humidityLevel, 1)
        let active = try XCTUnwrap(p3c.activeSpool)
        XCTAssertEqual(active.slot, 1)
        XCTAssertEqual(active.material, "PLA")

        // An idle HT module (DryStatus::Off in state bits 2-5) does not report drying time left, and legacy "amsB" decodes as ams3p.
        var doc = ReportDocument()
        doc.apply(["info": ["command": "get_version", "module": [["name": "n11a", "product_name": "AMS 3P", "sw_ver": "01.00.00.00"]]]])
        doc.apply(["print": [
            "gcode_state": "IDLE",
            "ams": ["ams": [["id": "33", "tray": [["id": "0", "tray_type": ""]]]], "tray_exist_bits": "0"],
            "device": ["ht": ["state": 1, "remain_time": 42, "temp_cur": "27.5", "humidity_raw": "33", "humidity_level": "3"]],
        ]])
        let idle = ReportParser.status(from: doc, hms: .shared)
        let idleUnit = try XCTUnwrap(idle.ams.first)
        XCTAssertEqual(idleUnit.kind, .ams3p)
        XCTAssertEqual(idleUnit.dryingMinutesLeft, 0)
        XCTAssertEqual(idleUnit.temperature, 27.5)
        XCTAssertEqual(idleUnit.humidity, 33)
        XCTAssertEqual(idleUnit.humidityLevel, 3)

        let legacyKind = try JSONDecoder().decode(AMSKind.self, from: Data(#""amsB""#.utf8))
        XCTAssertEqual(legacyKind, .ams3p)

        // When the HT module is actively running (state bits 2-5 non-zero) even at remain_time 0, its readings take precedence over zone_info.
        var activeZeroDoc = ReportDocument()
        activeZeroDoc.apply(["info": ["command": "get_version", "module": [["name": "n11a/33", "product_name": "AMS 3P", "sw_ver": "01.00.00.00"]]]])
        activeZeroDoc.apply(["print": [
            "gcode_state": "RUNNING",
            "ams": ["ams": [[
                "id": "33",
                "zone_info": [["humidity_raw": "44", "humidity": "2", "temp": "25.0"]],
                "tray": [["id": "0", "tray_type": ""]],
            ]], "tray_exist_bits": "0"],
            "device": ["ht": ["state": 9, "remain_time": 0, "temp_cur": "58.0", "humidity_raw": "19", "humidity_level": "5"]],
        ]])
        let activeZero = try XCTUnwrap(ReportParser.status(from: activeZeroDoc, hms: .shared).ams.first)
        XCTAssertEqual(activeZero.kind, .ams3p)
        XCTAssertEqual(activeZero.dryingMinutesLeft, 0)
        XCTAssertEqual(activeZero.temperature, 58.0)
        XCTAssertEqual(activeZero.humidity, 19)
        XCTAssertEqual(activeZero.humidityLevel, 1)

        // When the HT module is idle (state bits 2-5 == 0) alongside zone_info, the dampest sensor wins.
        var dampZoneDoc = ReportDocument()
        dampZoneDoc.apply(["print": [
            "gcode_state": "IDLE",
            "ams": ["ams": [[
                "id": "33", "type": 7,
                "zone_info": [["humidity_raw": "48", "humidity": "1", "temp": "24.5"]],
                "tray": [["id": "0", "tray_type": ""]],
            ]], "tray_exist_bits": "0"],
            "device": ["ht": ["state": 1, "remain_time": 0, "temp_cur": "26.0", "humidity_raw": "30", "humidity_level": "4"]],
        ]])
        let dampZone = try XCTUnwrap(ReportParser.status(from: dampZoneDoc, hms: .shared).ams.first)
        XCTAssertEqual(dampZone.humidity, 48)
        XCTAssertEqual(dampZone.humidityLevel, 5)
        XCTAssertEqual(dampZone.temperature, 24.5)
    }

    /// Numbers that aren't: "nan" and "inf" from a printer must not reach the widget snapshot (JSONEncoder
    /// refuses non-finite doubles) or crash the integer conversion.
    func testNonFiniteNumbersAreDropped() {
        XCTAssertNil(ReportParser.double("nan"))
        XCTAssertNil(ReportParser.double("inf"))
        XCTAssertNil(ReportParser.double(Double.infinity))
        XCTAssertEqual(ReportParser.double("38.4"), 38.4)
        XCTAssertNil(ReportParser.int("nan"))
        XCTAssertNil(ReportParser.int("1e300"))
        XCTAssertEqual(ReportParser.int("42"), 42)
        XCTAssertEqual(ReportParser.int("42.9"), 42)
    }

    /// A real A1 capture keeps its `chamber_light` state after fitting to the A1 model (issue #24).
    func testRealA1ReportKeepsLight() throws {
        let file = Self.shared.appendingPathComponent("scripts/emulator/a1-sample.json")
        let json = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? [String: Any])
        var doc = ReportDocument()
        doc.apply(try XCTUnwrap(json["pushall"] as? [String: Any]))
        var s = ReportParser.status(from: doc, hms: .shared)
        s.fit(to: PrinterModel.find(code: "N2S"))
        XCTAssertEqual(s.chamberLightOn, false)
        XCTAssertNil(s.chamberLight2On)
    }

    /// `ledctrl` matches Bambu Studio / OrcaSlicer timing fields, and `system` command acks are parsed alongside `print`.
    @MainActor
    func testLightCommandPayloadAndSystemAcks() throws {
        let payload = PrinterConnection.lightCommandPayload(node: "chamber_light", mode: "on")
        let system = try XCTUnwrap(payload["system"] as? [String: Any])
        XCTAssertEqual(system["command"] as? String, "ledctrl")
        XCTAssertEqual(system["led_node"] as? String, "chamber_light")
        XCTAssertEqual(system["led_mode"] as? String, "on")
        XCTAssertEqual(system["led_on_time"] as? Int, 500)
        XCTAssertEqual(system["led_off_time"] as? Int, 500)
        XCTAssertEqual(system["loop_times"] as? Int, 1)
        XCTAssertEqual(system["interval_time"] as? Int, 1000)

        let okAck = try XCTUnwrap(PrinterConnection.commandAck(from: [
            "system": ["command": "ledctrl", "led_node": "chamber_light", "result": "SUCCESS"],
        ]))
        XCTAssertEqual(okAck.command, "ledctrl")
        XCTAssertTrue(okAck.ok)
        XCTAssertNil(okAck.reason)

        let failAck = try XCTUnwrap(PrinterConnection.commandAck(from: [
            "system": ["command": "ledctrl", "led_node": "chamber_light", "result": "fail", "reason": "verify failed"],
        ]))
        XCTAssertEqual(failAck.command, "ledctrl")
        XCTAssertFalse(failAck.ok)
        XCTAssertEqual(failAck.reason, "verify failed")

        let printAck = try XCTUnwrap(PrinterConnection.commandAck(from: [
            "print": ["command": "pause", "result": "success"],
        ]))
        XCTAssertEqual(printAck.command, "pause")
        XCTAssertTrue(printAck.ok)

        XCTAssertNil(PrinterConnection.commandAck(from: [
            "print": ["command": "push_status", "result": "success"],
        ]))
    }

    func testEmptyAMS3PSlotsAreNeverPromotedByState() throws {
        let trays: [[String: Any]] = (0..<7).map { slot in
            [
                "id": "\(slot)",
                "tray_type": "",
                "tray_color": "00000000",
                "state": slot.isMultiple(of: 2) ? 9 : 11,
            ]
        }
        let bitCases: [String?] = [nil, "fe000000000", "0xfe000000000", "100000fe000000000"]
        for bits in bitCases {
            var ams: [String: Any] = ["ams": [["id": "33", "info": "240002007", "tray": trays]]]
            if let bits { ams["tray_exist_bits"] = bits }
            var doc = ReportDocument()
            doc.apply(["print": ["gcode_state": "IDLE", "ams": ams]])
            let status = ReportParser.status(from: doc, hms: .shared)
            let unit = try XCTUnwrap(status.ams.first)
            XCTAssertEqual(unit.kind, .ams3p)
            XCTAssertEqual(unit.spools.count, 7)
            XCTAssertTrue(unit.spools.allSatisfy { !$0.isLoaded }, "bits=\(bits ?? "nil")")
            XCTAssertEqual(status.allSpools.filter(\.isLoaded).count, 0, "bits=\(bits ?? "nil")")
        }
    }

    func testTrayStateNarrowsStaleMetadataAndKeepsRealBlackSpools() throws {
        let trays: [[String: Any]] = [
            [
                "id": "0", "tray_type": "PLA", "tray_sub_brands": "PLA Matte",
                "tray_color": "000000FF", "tray_info_idx": "GFA01", "tag_uid": "BB6D5EA8FC3E0100",
                "remain": 76, "state": 11,
            ],
            [
                "id": "1", "tray_type": "PLA", "tray_sub_brands": "",
                "tray_color": "000000FF", "tray_info_idx": "GFL99", "tag_uid": "0000000000000000",
                "remain": -1, "state": 11,
            ],
            [
                "id": "2", "tray_type": "PLA", "tray_sub_brands": "PLA Basic",
                "tray_color": "000000FF", "tray_info_idx": "GFA00", "state": 10,
            ],
        ]
        var doc = ReportDocument()
        doc.apply(["print": [
            "gcode_state": "IDLE",
            "ams": [
                "ams": [["id": "33", "info": "240002007", "tray": trays]],
                "tray_exist_bits": "e000000000",
                "tray_is_bbl_bits": "2000000000",
            ],
        ]])
        let unit = try XCTUnwrap(ReportParser.status(from: doc, hms: .shared).ams.first)
        XCTAssertEqual(unit.spools.count, 3)

        XCTAssertTrue(unit.spools[0].isLoaded)
        XCTAssertTrue(unit.spools[0].isBambu)
        XCTAssertEqual(unit.spools[0].color, "000000FF")
        XCTAssertEqual(unit.spools[0].material, "PLA")

        XCTAssertTrue(unit.spools[1].isLoaded)
        XCTAssertFalse(unit.spools[1].isBambu)
        XCTAssertEqual(unit.spools[1].color, "000000FF")
        XCTAssertEqual(unit.spools[1].material, "PLA")

        XCTAssertFalse(unit.spools[2].isLoaded)
    }

    func testHexBitArbitraryWidth() {
        XCTAssertEqual(ReportParser.hexBit("f", at: 0), true)
        XCTAssertEqual(ReportParser.hexBit("f", at: 3), true)
        XCTAssertEqual(ReportParser.hexBit("f", at: 4), false)
        XCTAssertEqual(ReportParser.hexBit("0", at: 37), false)
        XCTAssertEqual(ReportParser.hexBit("da000000000", at: 37), true)
        XCTAssertEqual(ReportParser.hexBit("da000000000", at: 38), false)
        XCTAssertEqual(ReportParser.hexBit("8000000000000000", at: 63), true)
        XCTAssertEqual(ReportParser.hexBit("8000000000000000", at: 62), false)
        XCTAssertEqual(ReportParser.hexBit("10000000000000000", at: 64), true)
        XCTAssertEqual(ReportParser.hexBit("10000000000000000", at: 63), false)
        XCTAssertEqual(ReportParser.hexBit("10000000000000000", at: 65), false)
        XCTAssertEqual(ReportParser.hexBit(" 0x0A ", at: 1), true)
        XCTAssertEqual(ReportParser.hexBit("0X0a", at: 3), true)
        XCTAssertEqual(ReportParser.hexBit("0X0a", at: 2), false)
        XCTAssertNil(ReportParser.hexBit(nil, at: 0))
        XCTAssertNil(ReportParser.hexBit("", at: 0))
        XCTAssertNil(ReportParser.hexBit("   ", at: 0))
        XCTAssertNil(ReportParser.hexBit("0x", at: 0))
        XCTAssertNil(ReportParser.hexBit("0x1g", at: 0))
        XCTAssertNil(ReportParser.hexBit("xyz", at: 0))
        XCTAssertNil(ReportParser.hexBit("ff", at: -1))
    }

    func testSpoolDetailOmitsEmptyMaterial() {
        let blank = Spool(id: 0, unit: 0, slot: 0, material: "", name: "", color: "00000000",
                          colors: ["00000000"], remain: nil, isLoaded: true, isBambu: false)
        XCTAssertEqual(blank.detailText, "#000000")

        var named = Spool(id: 0, unit: 0, slot: 0, material: "PLA", name: "Matte", color: "000000FF",
                          colors: ["000000FF"], remain: 80, isLoaded: true, isBambu: false)
        named.brand = "SUNLU"
        XCTAssertEqual(named.detailText, "SUNLU · PLA · #000000")
    }
}
