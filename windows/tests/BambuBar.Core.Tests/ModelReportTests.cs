using BambuBar.Core.Json;
using BambuBar.Core.Model;
using BambuBar.Core.Protocol;

namespace BambuBar.Core.Tests;

/// <summary>
/// Every Bambu Lab model's report, as the mock fleet sends it (shared/ModelReports, written by
/// <c>python3 shared/scripts/fleet/fleet.py --dump shared/ModelReports</c>), through the parser and the model's
/// capabilities: the app shows what the printer has and nothing it doesn't, placeholders included (a P1S sends a
/// chamber temperature of 5 without a sensor; an A1 sends "0" for fans it doesn't have). Ported from the Mac's
/// ModelReportTests.swift.
/// </summary>
public class ModelReportTests
{
    internal sealed record Report(PrinterModel Model, PrinterStatus Status, Dictionary<string, object?> Print);

    internal static List<Report> Reports()
    {
        var files = Directory.GetFiles(Repo.Shared("ModelReports"), "*.json").Order(StringComparer.Ordinal).ToList();
        Assert.NotEmpty(files);
        return files.Select(file =>
        {
            var json = Assert.IsType<Dictionary<string, object?>>(PlainJson.Parse(File.ReadAllText(file)));
            var code = Assert.IsType<string>(json["model"]);
            var serial = Assert.IsType<string>(json["serial"]);
            var model = PrinterModel.Find(code, serial);
            Assert.True(model is not null, $"{code} isn't in PrinterModel.All");
            Assert.True(model.Code == code, $"{serial} found as {model.Name}");
            var doc = new ReportDocument();
            doc.Apply(new() { ["print"] = Assert.IsType<Dictionary<string, object?>>(json["print"]) });
            var status = ReportParser.Status(doc, HmsCatalog.Shared);
            status.FitTo(model);
            return new Report(model, status, doc.Print);
        }).ToList();
    }

    [Fact]
    public void EveryModelHasAReport()
    {
        var covered = Reports().Select(r => r.Model.Code).ToHashSet();
        Assert.Equal(PrinterModel.All.Select(m => m.Code).ToHashSet(), covered);
    }

    [Fact]
    public void OnlyWhatTheModelHasShows()
    {
        foreach (var (model, s, _) in Reports())
        {
            var name = model.Name;
            Assert.True(s.Chamber is not null == model.HasChamberSensor, $"{name}: chamber temperature");
            Assert.True(s.ChamberTarget is not null == model.ChamberHeaterMax is not null, $"{name}: chamber heater target");
            Assert.True(s.AuxFan is not null == model.HasAuxFan, $"{name}: aux fan");
            Assert.True(s.ExhaustFan is not null == model.HasChamberFan, $"{name}: chamber fan");
            Assert.True(s.PartFan is not null, $"{name}: part cooling fan");
            Assert.True(s.ChamberLightOn is not null == model.HasChamberLight, $"{name}: chamber light");
            Assert.True(s.SecondNozzle is not null == (model.NozzleCount == 2), $"{name}: second nozzle");
            if (!model.IsEnclosed) Assert.True(s.DoorOpen is null, $"{name}: door on an open printer");
            foreach (var unit in s.Ams.Where(u => u.Kind == AmsKind.Lite))
            {
                Assert.True(unit.Humidity is null, $"{name}: AMS Lite humidity");
                Assert.True(unit.HumidityLevel is null, $"{name}: AMS Lite humidity level");
                Assert.True(unit.Temperature is null, $"{name}: AMS Lite temperature");
            }
            Assert.True(s.ExternalSpool is not null, $"{name}: external spool (vt_tray or vir_slot)");
            Assert.True(s.Nozzle.Target > 0, $"{name}: printing nozzle target");
        }
    }

    /// <summary>Each model's <c>lights_report</c>, from the real reports: two chamber bars on the H2 series, one
    /// chamber bar plus the toolhead light on X1, P2S, P3C, X2D and H3C, and a single <c>chamber_light</c> on P1 and
    /// the A series. The chamber counts as lit when either bar is on.</summary>
    [Fact]
    public void ChamberLightsMatchThePrinter()
    {
        string[] twoBars = ["chamber_light", "work_light", "chamber_light2"];
        string[] withToolhead = ["chamber_light", "work_light"];
        string[] chamberOnly = ["chamber_light"];
        var expected = new Dictionary<string, string[]>
        {
            ["O1C"] = twoBars, ["O1D"] = twoBars, ["O1E"] = twoBars, ["O1S"] = twoBars,
            ["BL-P001"] = withToolhead, ["BL-P002"] = withToolhead, ["C13"] = withToolhead,
            ["N6"] = withToolhead, ["N7"] = withToolhead, ["N10"] = withToolhead, ["N11"] = withToolhead,
            ["C11"] = chamberOnly, ["C12"] = chamberOnly, ["N1"] = chamberOnly, ["N2S"] = chamberOnly, ["N9"] = chamberOnly,
        };
        Assert.Equal(PrinterModel.All.Select(m => m.Code).ToHashSet(), expected.Keys.ToHashSet());
        foreach (var (model, status, print) in Reports())
        {
            var nodes = Cast.DictArray(print.GetValueOrDefault("lights_report"))?
                .Select(light => Cast.AsString(light.GetValueOrDefault("node")) ?? "").ToList() ?? [];
            Assert.Equal(expected[model.Code], nodes);
            Assert.True(status.ChamberLightOn is not null, $"{model.Name}: chamber_light preserved");
        }
        var doc = new ReportDocument();
        doc.Apply(new()
        {
            ["print"] = new Dictionary<string, object?>
            {
                ["lights_report"] = new List<object?>
                {
                    new Dictionary<string, object?> { ["node"] = "chamber_light", ["mode"] = "off" },
                    new Dictionary<string, object?> { ["node"] = "work_light", ["mode"] = "flashing" },
                    new Dictionary<string, object?> { ["node"] = "chamber_light2", ["mode"] = "on" },
                },
            },
        });
        Assert.Equal(true, ReportParser.Status(doc, HmsCatalog.Shared).ChamberLightOn);
    }

    /// <summary>The door shows only for printers that say they have a sensor (<c>fun</c> bit 12), as Bambu Studio checks.</summary>
    [Fact]
    public void DoorFollowsTheSensorFlag()
    {
        foreach (var (model, s, print) in Reports())
        {
            var fun = Cast.ParseHex(print.GetValueOrDefault("fun") as string) ?? 0;
            Assert.True(s.DoorOpen is not null == ((fun & (1UL << 12)) != 0 && print.ContainsKey("stat")), model.Name);
        }
    }

    /// <summary>The X1E reports its chamber heater in the flat format: <c>chamber_temper</c> and <c>ctt</c>.</summary>
    [Fact]
    public void X1EChamberTargetFromTheFlatFormat()
    {
        var x1e = Reports().Single(r => r.Model.Code == "C13");
        Assert.False(x1e.Print.ContainsKey("device"));
        Assert.NotNull(x1e.Status.Chamber);
        Assert.NotNull(x1e.Status.ChamberTarget);
    }

    /// <summary>A real H3C report (shared/scripts/emulator/h3c-sample.json, idle, from ha-bambulab issue 2209): its AMS
    /// 3H has nine slots and measures humidity per drying zone, nine hotends sit in its rack, nine virtual slots, five
    /// fans.</summary>
    [Fact]
    public void RealH3CReport()
    {
        var json = Assert.IsType<Dictionary<string, object?>>(
            PlainJson.Parse(File.ReadAllText(Repo.Shared("scripts", "emulator", "h3c-sample.json"))));
        var doc = new ReportDocument();
        doc.Apply(Assert.IsType<Dictionary<string, object?>>(json["get_version"]));
        doc.Apply(Assert.IsType<Dictionary<string, object?>>(json["pushall"]));
        var s = ReportParser.Status(doc, HmsCatalog.Shared);
        s.FitTo(PrinterModel.Find("N10"));

        var unit = Assert.Single(s.Ams);
        Assert.Equal(AmsKind.Ams3H, unit.Kind);
        Assert.Equal("AMS 3H", unit.Title);
        Assert.Equal(Enumerable.Range(0, 9), unit.Spools.Select(sp => sp.Slot));
        Assert.DoesNotContain(unit.Spools, sp => sp.IsLoaded);
        int[] otherIds = [Spool.ExternalId, .. Enumerable.Range(0, 16), .. Enumerable.Range(128, 8)];
        Assert.Empty(unit.Spools.Select(sp => sp.Id).Intersect(otherIds));
        // The dampest of its two zones: 46 %, level 1 of Bambu Studio's 5 (wettest) shown as 5, at 25.2 °C.
        Assert.Equal(46, unit.Humidity);
        Assert.Equal(5, unit.HumidityLevel);
        Assert.Equal(25.2, unit.Temperature);

        Assert.Equal(22, s.Chamber);
        Assert.Equal(false, s.DoorOpen);
        Assert.Equal(false, s.ChamberLightOn);
        Assert.Equal("HS01", s.NozzleType);
        Assert.Equal(0.4, s.NozzleDiameter);
        Assert.Null(s.SecondNozzle);
        foreach (var (name, fan) in new[] { ("part", s.PartFan), ("right aux", s.AuxFan), ("left aux", s.LeftAuxFan),
                                            ("exhaust", s.ExhaustFan), ("chamber", s.CirculationFan) })
        {
            Assert.True(fan == 0, name);
        }
        var external = Assert.IsType<Spool>(s.ExternalSpool);
        Assert.False(external.IsLoaded);
        Assert.Null(s.ActiveSpoolId);
    }

    /// <summary>The fleet's H3C, printing from the AMS 3H's first slot: the slot comes from the extruder's <c>snow</c>
    /// (unit 32 &lt;&lt; 8 | slot), the loaded slots from <c>tray_exist_bits</c> bits 28 and up.</summary>
    [Fact]
    public void H3CPrintingFromTheAms3H()
    {
        var h3c = Reports().First(r => r.Status.Ams.FirstOrDefault()?.Kind == AmsKind.Ams3H).Status;
        var unit = h3c.Ams[0];
        Assert.Equal([0, 1, 2, 3], unit.Spools.Where(sp => sp.IsLoaded).Select(sp => sp.Slot));
        var active = Assert.IsType<Spool>(h3c.ActiveSpool);
        Assert.Equal(0, active.Slot);
        Assert.Equal("ABS", active.Material);
        Assert.NotNull(h3c.LeftAuxFan);
        Assert.NotNull(h3c.CirculationFan);
    }

    /// <summary>The fleet's P3C with its 7-slot AMS 3P (reconstructed from Bambu Studio's N11 profile): type 7,
    /// its slots at <c>tray_exist_bits</c> 37 and up, numbered 1–7, per-zone ambient climate, four fans (including
    /// left aux, no separate chamber circulation fan), and no chamber heater target.</summary>
    [Fact]
    public void P3CWithTheAms3P()
    {
        var p3c = Reports().First(r => r.Model.Code == "N11" && (r.Status.Ams.FirstOrDefault()?.DryingMinutesLeft ?? 0) == 0).Status;
        var unit = p3c.Ams[0];
        Assert.Equal(AmsKind.Ams3P, unit.Kind);
        Assert.Equal("AMS 3P", unit.Title);
        Assert.Equal([0, 2, 3, 5, 6], unit.Spools.Where(sp => sp.IsLoaded).Select(sp => sp.Slot));
        Assert.Equal(Enumerable.Range(1, 7).Select(i => i.ToString()), unit.Spools.Select(sp => sp.Label));
        Assert.Equal(Enumerable.Range(1, 7).Select(i => $"Slot {i}"), unit.Spools.Select(sp => sp.SlotName));
        Assert.Equal("AMS 3P, AMS, AMS 2 Pro, AMS HT", PrinterModel.Find("N11")?.FilamentSystemsText);
        Assert.Equal(38, unit.Humidity);
        Assert.Equal(4, unit.HumidityLevel);
        Assert.Equal(25.4, unit.Temperature);
        Assert.Equal(0, unit.DryingMinutesLeft);
        Assert.NotNull(p3c.LeftAuxFan);
        Assert.Null(p3c.CirculationFan);
        Assert.NotNull(p3c.Chamber);
        Assert.Null(p3c.ChamberTarget);
        var active = Assert.IsType<Spool>(p3c.ActiveSpool);
        Assert.Equal(2, active.Slot);
        Assert.Equal("PETG", active.Material);
    }

    /// <summary>The fleet's P3C with the optional HT drying module (<c>device.ht</c>, Bambu Studio's DevDryer.cpp):
    /// reports drying time left and the dryer's active temperature and humidity on the AMS 3P unit.</summary>
    [Fact]
    public void P3CWithHtDryerModule()
    {
        var p3c = Reports().First(r => r.Model.Code == "N11" && (r.Status.Ams.FirstOrDefault()?.DryingMinutesLeft ?? 0) > 0).Status;
        var unit = p3c.Ams[0];
        Assert.Equal(AmsKind.Ams3P, unit.Kind);
        Assert.Equal("AMS 3P", unit.Title);
        Assert.Equal(185, unit.DryingMinutesLeft);
        Assert.Equal(65.0, unit.Temperature);
        Assert.Equal(18, unit.Humidity);
        Assert.Equal(1, unit.HumidityLevel);
        var active = Assert.IsType<Spool>(p3c.ActiveSpool);
        Assert.Equal(1, active.Slot);
        Assert.Equal("PLA", active.Material);

        // An idle HT module (DryStatus::Off in state bits 2-5) does not report drying time left, and legacy "AmsB" decodes as Ams3P.
        var doc = new ReportDocument();
        doc.Apply(new()
        {
            ["info"] = new Dictionary<string, object?>
            {
                ["command"] = "get_version",
                ["module"] = new List<object?> { new Dictionary<string, object?> { ["name"] = "n11a", ["product_name"] = "AMS 3P", ["sw_ver"] = "01.00.00.00" } },
            },
        });
        doc.Apply(new()
        {
            ["print"] = new Dictionary<string, object?>
            {
                ["gcode_state"] = "IDLE",
                ["ams"] = new Dictionary<string, object?>
                {
                    ["ams"] = new List<object?> { new Dictionary<string, object?> { ["id"] = "33", ["tray"] = new List<object?> { new Dictionary<string, object?> { ["id"] = "0", ["tray_type"] = "" } } } },
                    ["tray_exist_bits"] = "0",
                },
                ["device"] = new Dictionary<string, object?>
                {
                    ["ht"] = new Dictionary<string, object?> { ["state"] = 1L, ["remain_time"] = 42L, ["temp_cur"] = "27.5", ["humidity_raw"] = "33", ["humidity_level"] = "3" },
                },
            },
        });
        var idle = ReportParser.Status(doc, HmsCatalog.Shared);
        var idleUnit = Assert.Single(idle.Ams);
        Assert.Equal(AmsKind.Ams3P, idleUnit.Kind);
        Assert.Equal(0, idleUnit.DryingMinutesLeft);
        Assert.Equal(27.5, idleUnit.Temperature);
        Assert.Equal(33, idleUnit.Humidity);
        Assert.Equal(3, idleUnit.HumidityLevel);

        Assert.Equal(AmsKind.Ams3P, System.Text.Json.JsonSerializer.Deserialize<AmsKind>("\"AmsB\""));

        // Active HT dryer with remain_time 0 still prefers HT readings over zone_info.
        var activeZeroDoc = new ReportDocument();
        activeZeroDoc.Apply(new()
        {
            ["info"] = new Dictionary<string, object?>
            {
                ["command"] = "get_version",
                ["module"] = new List<object?> { new Dictionary<string, object?> { ["name"] = "n11a/33", ["product_name"] = "AMS 3P", ["sw_ver"] = "01.00.00.00" } },
            },
        });
        activeZeroDoc.Apply(new()
        {
            ["print"] = new Dictionary<string, object?>
            {
                ["gcode_state"] = "RUNNING",
                ["ams"] = new Dictionary<string, object?>
                {
                    ["ams"] = new List<object?>
                    {
                        new Dictionary<string, object?>
                        {
                            ["id"] = "33",
                            ["zone_info"] = new List<object?> { new Dictionary<string, object?> { ["humidity_raw"] = "44", ["humidity"] = "2", ["temp"] = "25.0" } },
                            ["tray"] = new List<object?> { new Dictionary<string, object?> { ["id"] = "0", ["tray_type"] = "" } },
                        },
                    },
                    ["tray_exist_bits"] = "0",
                },
                ["device"] = new Dictionary<string, object?>
                {
                    ["ht"] = new Dictionary<string, object?> { ["state"] = 9L, ["remain_time"] = 0L, ["temp_cur"] = "58.0", ["humidity_raw"] = "19", ["humidity_level"] = "5" },
                },
            },
        });
        var activeZero = Assert.Single(ReportParser.Status(activeZeroDoc, HmsCatalog.Shared).Ams);
        Assert.Equal(AmsKind.Ams3P, activeZero.Kind);
        Assert.Equal(0, activeZero.DryingMinutesLeft);
        Assert.Equal(58.0, activeZero.Temperature);
        Assert.Equal(19, activeZero.Humidity);
        Assert.Equal(1, activeZero.HumidityLevel);

        // Idle HT dryer alongside zone_info picks the dampest reading.
        var dampZoneDoc = new ReportDocument();
        dampZoneDoc.Apply(new()
        {
            ["print"] = new Dictionary<string, object?>
            {
                ["gcode_state"] = "IDLE",
                ["ams"] = new Dictionary<string, object?>
                {
                    ["ams"] = new List<object?>
                    {
                        new Dictionary<string, object?>
                        {
                            ["id"] = "33", ["type"] = 7L,
                            ["zone_info"] = new List<object?> { new Dictionary<string, object?> { ["humidity_raw"] = "48", ["humidity"] = "1", ["temp"] = "24.5" } },
                            ["tray"] = new List<object?> { new Dictionary<string, object?> { ["id"] = "0", ["tray_type"] = "" } },
                        },
                    },
                    ["tray_exist_bits"] = "0",
                },
                ["device"] = new Dictionary<string, object?>
                {
                    ["ht"] = new Dictionary<string, object?> { ["state"] = 1L, ["remain_time"] = 0L, ["temp_cur"] = "26.0", ["humidity_raw"] = "30", ["humidity_level"] = "4" },
                },
            },
        });
        var dampZone = Assert.Single(ReportParser.Status(dampZoneDoc, HmsCatalog.Shared).Ams);
        Assert.Equal(48, dampZone.Humidity);
        Assert.Equal(5, dampZone.HumidityLevel);
        Assert.Equal(24.5, dampZone.Temperature);
    }

    /// <summary>Numbers that aren't: "nan" and "inf" from a printer must not reach the widget state or break the
    /// integer conversion.</summary>
    [Fact]
    public void NonFiniteNumbersAreDropped()
    {
        Assert.Null(ReportParser.Double("nan"));
        Assert.Null(ReportParser.Double("inf"));
        Assert.Null(ReportParser.Double(double.PositiveInfinity));
        Assert.Equal(38.4, ReportParser.Double("38.4"));
        Assert.Null(ReportParser.Int("nan"));
        Assert.Null(ReportParser.Int("1e300"));
        Assert.Equal(42, ReportParser.Int("42"));
        Assert.Equal(42, ReportParser.Int("42.9"));
    }

    /// <summary>A real A1 capture keeps its <c>chamber_light</c> state after fitting to the A1 model (issue #24).</summary>
    [Fact]
    public void RealA1ReportKeepsLight()
    {
        var json = Assert.IsType<Dictionary<string, object?>>(
            PlainJson.Parse(File.ReadAllText(Repo.Shared("scripts", "emulator", "a1-sample.json"))));
        var doc = new ReportDocument();
        doc.Apply(Assert.IsType<Dictionary<string, object?>>(json["pushall"]));
        var s = ReportParser.Status(doc, HmsCatalog.Shared);
        s.FitTo(PrinterModel.Find("N2S"));
        Assert.Equal(false, s.ChamberLightOn);
    }

    /// <summary><c>ledctrl</c> matches Bambu Studio / OrcaSlicer timing fields, and <c>system</c> acks are parsed alongside <c>print</c>.</summary>
    [Fact]
    public void LightCommandPayloadAndSystemAcks()
    {
        var body = PrinterConnection.LightCommandBody("chamber_light", "on");
        Assert.Equal("ledctrl", body["command"]);
        Assert.Equal("chamber_light", body["led_node"]);
        Assert.Equal("on", body["led_mode"]);
        Assert.Equal(500, body["led_on_time"]);
        Assert.Equal(500, body["led_off_time"]);
        Assert.Equal(1, body["loop_times"]);
        Assert.Equal(1000, body["interval_time"]);

        var okAck = PrinterConnection.CommandAck(new()
        {
            ["system"] = new Dictionary<string, object?> { ["command"] = "ledctrl", ["led_node"] = "chamber_light", ["result"] = "SUCCESS" },
        });
        Assert.Equal(("ledctrl", true, (string?)null), okAck);

        var failAck = PrinterConnection.CommandAck(new()
        {
            ["system"] = new Dictionary<string, object?> { ["command"] = "ledctrl", ["led_node"] = "chamber_light", ["result"] = "fail", ["reason"] = "verify failed" },
        });
        Assert.Equal(("ledctrl", false, "verify failed"), failAck);

        var printAck = PrinterConnection.CommandAck(new()
        {
            ["print"] = new Dictionary<string, object?> { ["command"] = "pause", ["result"] = "success" },
        });
        Assert.Equal(("pause", true, (string?)null), printAck);

        Assert.Null(PrinterConnection.CommandAck(new()
        {
            ["print"] = new Dictionary<string, object?> { ["command"] = "push_status", ["result"] = "success" },
        }));
    }

    [Fact]
    public void EmptyAms3PSlotsAreNeverPromotedByState()
    {
        var trays = Enumerable.Range(0, 7).Select(slot => (object?)new Dictionary<string, object?>
        {
            ["id"] = slot.ToString(),
            ["tray_type"] = "",
            ["tray_color"] = "00000000",
            ["state"] = slot % 2 == 0 ? 9L : 11L,
        }).ToList();

        foreach (var bits in new string?[] { null, "fe000000000", "0xfe000000000", "100000fe000000000" })
        {
            var ams = new Dictionary<string, object?>
            {
                ["ams"] = new List<object?> { new Dictionary<string, object?> { ["id"] = "33", ["info"] = "240002007", ["tray"] = trays } },
            };
            if (bits is not null) ams["tray_exist_bits"] = bits;
            var doc = new ReportDocument();
            doc.Apply(new() { ["print"] = new Dictionary<string, object?> { ["gcode_state"] = "IDLE", ["ams"] = ams } });
            var status = ReportParser.Status(doc, HmsCatalog.Shared);
            var unit = Assert.Single(status.Ams);
            Assert.Equal(AmsKind.Ams3P, unit.Kind);
            Assert.Equal(7, unit.Spools.Count);
            Assert.DoesNotContain(unit.Spools, sp => sp.IsLoaded);
            Assert.Equal(0, status.AllSpools.Count(sp => sp.IsLoaded));
        }
    }

    [Fact]
    public void TrayStateNarrowsStaleMetadataAndKeepsRealBlackSpools()
    {
        var trays = new List<object?>
        {
            new Dictionary<string, object?>
            {
                ["id"] = "0", ["tray_type"] = "PLA", ["tray_sub_brands"] = "PLA Matte",
                ["tray_color"] = "000000FF", ["tray_info_idx"] = "GFA01", ["tag_uid"] = "BB6D5EA8FC3E0100",
                ["remain"] = 76L, ["state"] = 11L,
            },
            new Dictionary<string, object?>
            {
                ["id"] = "1", ["tray_type"] = "PLA", ["tray_sub_brands"] = "",
                ["tray_color"] = "000000FF", ["tray_info_idx"] = "GFL99", ["tag_uid"] = "0000000000000000",
                ["remain"] = -1L, ["state"] = 11L,
            },
            new Dictionary<string, object?>
            {
                ["id"] = "2", ["tray_type"] = "PLA", ["tray_sub_brands"] = "PLA Basic",
                ["tray_color"] = "000000FF", ["tray_info_idx"] = "GFA00", ["state"] = 10L,
            },
        };
        var doc = new ReportDocument();
        doc.Apply(new()
        {
            ["print"] = new Dictionary<string, object?>
            {
                ["gcode_state"] = "IDLE",
                ["ams"] = new Dictionary<string, object?>
                {
                    ["ams"] = new List<object?> { new Dictionary<string, object?> { ["id"] = "33", ["info"] = "240002007", ["tray"] = trays } },
                    ["tray_exist_bits"] = "e000000000",
                    ["tray_is_bbl_bits"] = "2000000000",
                },
            },
        });
        var unit = Assert.Single(ReportParser.Status(doc, HmsCatalog.Shared).Ams);
        Assert.Equal(3, unit.Spools.Count);

        Assert.True(unit.Spools[0].IsLoaded);
        Assert.True(unit.Spools[0].IsBambu);
        Assert.Equal("000000FF", unit.Spools[0].Color);
        Assert.Equal("PLA", unit.Spools[0].Material);

        Assert.True(unit.Spools[1].IsLoaded);
        Assert.False(unit.Spools[1].IsBambu);
        Assert.Equal("000000FF", unit.Spools[1].Color);
        Assert.Equal("PLA", unit.Spools[1].Material);

        Assert.False(unit.Spools[2].IsLoaded);
    }

    [Fact]
    public void HexBitArbitraryWidth()
    {
        Assert.Equal(true, ReportParser.HexBit("f", 0));
        Assert.Equal(true, ReportParser.HexBit("f", 3));
        Assert.Equal(false, ReportParser.HexBit("f", 4));
        Assert.Equal(false, ReportParser.HexBit("0", 37));
        Assert.Equal(true, ReportParser.HexBit("da000000000", 37));
        Assert.Equal(false, ReportParser.HexBit("da000000000", 38));
        Assert.Equal(true, ReportParser.HexBit("8000000000000000", 63));
        Assert.Equal(false, ReportParser.HexBit("8000000000000000", 62));
        Assert.Equal(true, ReportParser.HexBit("10000000000000000", 64));
        Assert.Equal(false, ReportParser.HexBit("10000000000000000", 63));
        Assert.Equal(false, ReportParser.HexBit("10000000000000000", 65));
        Assert.Equal(true, ReportParser.HexBit(" 0x0A ", 1));
        Assert.Equal(true, ReportParser.HexBit("0X0a", 3));
        Assert.Equal(false, ReportParser.HexBit("0X0a", 2));
        Assert.Null(ReportParser.HexBit(null, 0));
        Assert.Null(ReportParser.HexBit("", 0));
        Assert.Null(ReportParser.HexBit("   ", 0));
        Assert.Null(ReportParser.HexBit("0x", 0));
        Assert.Null(ReportParser.HexBit("0x1g", 0));
        Assert.Null(ReportParser.HexBit("xyz", 0));
        Assert.Null(ReportParser.HexBit("ff", -1));
    }
}
