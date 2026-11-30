import AppKit
import SwiftUI
import UniformTypeIdentifiers

/// Live-only-when-visible diagnostics page: connected printer capabilities, filterable event stream,
/// and sanitized JSON export (no access codes, full serials, or IP addresses).
struct ActivityPage: View {
    @Environment(PrinterStore.self) private var store

    var body: some View {
        VStack(alignment: .leading, spacing: 22) {
            PageHeader(title: "Activity") {
                HStack(spacing: 8) {
                    Button { store.activity.clear() } label: {
                        Label("Clear", systemImage: "trash")
                    }
                    .controlSize(.small)
                    .disabled(store.activity.visibleEntries.isEmpty)
                    .fixedSize()

                    Button { exportJSON() } label: {
                        Label("Export…", systemImage: "square.and.arrow.up")
                    }
                    .controlSize(.small)
                    .fixedSize()
                }
            }

            ActivityCapabilitiesCard()
            ActivityEventsCard()
        }
        .onAppear { store.activity.startMonitoring() }
        .onDisappear { store.activity.stopMonitoring() }
    }

    // MARK: - Export

    private func exportJSON() {
        let panel = NSSavePanel()
        panel.allowedContentTypes = [.json]
        let date = Date().formatted(.iso8601.year().month().day())
        panel.nameFieldStringValue = "Bambu Bar Activity \(date).json"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        do {
            let data = try store.exportActivityJSON()
            try data.write(to: url, options: .atomic)
            store.showToast(String(localized: "Activity exported"))
        } catch {
            store.showToast(error.localizedDescription, error: true)
        }
    }
}

/// Isolated child view so ~1 Hz printer status reports invalidate only this card, never the event list.
private struct ActivityCapabilitiesCard: View {
    @Environment(PrinterStore.self) private var store

    var body: some View {
        let summaries = store.capabilitySummaries()
        SettingsGroup("Reported Capabilities", symbol: "list.bullet.rectangle") {
            if summaries.isEmpty {
                Label("No printer configured", systemImage: "printer")
                    .font(.system(size: 12))
                    .foregroundStyle(.secondary)
            } else {
                VStack(alignment: .leading, spacing: 14) {
                    ForEach(Array(summaries.enumerated()), id: \.element.id) { idx, cap in
                        if idx > 0 { Divider() }
                        capabilitySection(cap)
                    }
                }
            }
        }
    }

    private func capabilitySection(_ cap: ActivityLog.CapabilitySummary) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 8) {
                Image(systemName: cap.isOnline ? "checkmark.circle.fill" : "circle.dashed")
                    .foregroundStyle(cap.isOnline ? Palette.accent : .secondary)
                    .font(.system(size: 12, weight: .semibold))
                Text(verbatim: cap.printerName)
                    .font(.system(size: 13, weight: .semibold))
                Text(verbatim: cap.modelName)
                    .font(.system(size: 11.5, weight: .medium))
                    .foregroundStyle(.secondary)
                if !cap.serialPrefix.isEmpty {
                    Text(verbatim: "\(cap.serialPrefix)…")
                        .font(.system(size: 11, design: .monospaced))
                        .foregroundStyle(.tertiary)
                }
                Spacer()
                Text(cap.isOnline ? String(localized: "Online") : String(localized: "Offline"))
                    .font(.system(size: 11, weight: .medium))
                    .foregroundStyle(cap.isOnline ? Palette.accent : .secondary)
            }

            let items: [(String, Bool, String)] = [
                (String(localized: "AMS"), cap.amsCount > 0, cap.amsCount > 0 ? "\(cap.amsCount)" : ""),
                (String(localized: "Chamber sensor"), cap.hasChamberSensor, cap.hasChamberHeater ? String(localized: "Heated") : ""),
                (String(localized: "Chamber light"), cap.hasChamberLight, cap.hasDualLight ? String(localized: "Dual") : ""),
                (String(localized: "Camera"), cap.cameraEnabled, cap.cameraEnabled ? String(localized: "Enabled") : String(localized: "Off")),
                (String(localized: "Nozzles"), true, "\(cap.nozzleCount)"),
                (String(localized: "Aux & chamber fans"), cap.hasAuxFan || cap.hasChamberFan, fanDetail(cap)),
            ]

            Grid(alignment: .leading, horizontalSpacing: 24, verticalSpacing: 8) {
                ForEach(0..<((items.count + 1) / 2), id: \.self) { row in
                    GridRow {
                        capabilityRow(items[row * 2])
                        if row * 2 + 1 < items.count {
                            capabilityRow(items[row * 2 + 1])
                        }
                    }
                }
            }
        }
    }

    private func capabilityRow(_ item: (String, Bool, String)) -> some View {
        HStack(spacing: 8) {
            Image(systemName: item.1 ? "checkmark" : "minus")
                .font(.system(size: 10, weight: .bold))
                .foregroundStyle(item.1 ? Palette.accent : .secondary)
                .frame(width: 12)
            Text(item.0)
                .font(.system(size: 12, weight: .medium))
                .foregroundStyle(item.1 ? .primary : .secondary)
            Spacer(minLength: 8)
            if !item.2.isEmpty {
                Text(verbatim: item.2)
                    .font(.system(size: 11.5))
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .accessibilityElement(children: .combine)
    }

    private func fanDetail(_ cap: ActivityLog.CapabilitySummary) -> String {
        switch (cap.hasAuxFan, cap.hasChamberFan) {
        case (true, true): return String(localized: "Aux · Chamber")
        case (true, false): return String(localized: "Aux")
        case (false, true): return String(localized: "Chamber")
        case (false, false): return ""
        }
    }
}

/// Isolated event stream view: observes `store.activity.visibleEntries`, `store.hasMultiplePrinters`,
/// and per-printer `ignoredIssues` (not 1 Hz status reports), renders lazily with a bounded page size,
/// and redacts IPs/hosts/serials in displayed rows.
private struct ActivityEventsCard: View {
    @Environment(PrinterStore.self) private var store
    @State private var filter: ActivityLog.Category?
    @State private var displayLimit = 200
    @FocusState private var focusedIgnoreEntry: UUID?
    @FocusState private var focusedAllFilter: Bool

    private func filtered() -> [ActivityLog.Entry] {
        let reversed = store.activity.visibleEntries.reversed()
        guard let filter else { return Array(reversed) }
        return reversed.filter { $0.category == filter }
    }

    var body: some View {
        let entries = filtered()
        let shown = Array(entries.prefix(displayLimit))
        let hasMore = entries.count > shown.count
        let showPrinterName = store.hasMultiplePrinters

        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 8) {
                Label("Events", systemImage: "waveform.path.ecg")
                    .font(.system(size: 13, weight: .semibold))
                Spacer()
                filterBar
            }

            VStack(alignment: .leading, spacing: 0) {
                if entries.isEmpty {
                    Text("No activity recorded yet.")
                        .font(.system(size: 12))
                        .foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(16)
                } else {
                    ScrollView {
                        LazyVStack(alignment: .leading, spacing: 0) {
                            ForEach(Array(shown.enumerated()), id: \.element.id) { idx, entry in
                                if idx > 0 { Divider().padding(.leading, 34) }
                                eventRow(entry, showPrinterName: showPrinterName, shownEntries: shown)
                            }
                            if hasMore {
                                Divider().padding(.leading, 34)
                                HStack {
                                    Spacer()
                                    Button("Show more") { displayLimit += 200 }
                                        .buttonStyle(.link)
                                        .font(.system(size: 11.5, weight: .medium))
                                    Spacer()
                                }
                                .padding(.vertical, 8)
                            }
                        }
                        .padding(.vertical, 6)
                    }
                    .scrollBounceBehavior(.basedOnSize)
                    .frame(minHeight: 220, maxHeight: 360)
                }
            }
            .panel(radius: 16, padding: 0)
        }
        .onChange(of: filter) { _, _ in displayLimit = 200 }
    }

    private var filterBar: some View {
        HStack(spacing: 4) {
            filterChip(title: String(localized: "All"), active: filter == nil) { filter = nil }
                .focused($focusedAllFilter)
            ForEach(ActivityLog.Category.allCases) { category in
                filterChip(title: category.title, active: filter == category) { filter = category }
            }
        }
    }

    private func filterChip(title: String, active: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(.system(size: 11, weight: active ? .semibold : .medium))
                .foregroundStyle(active ? Palette.tint : .secondary)
                .padding(.horizontal, 9)
                .padding(.vertical, 4)
                .background(Capsule().fill(active ? Palette.tint.opacity(0.15) : Color.primary.opacity(0.05)))
        }
        .buttonStyle(.plain)
    }

    private func ignorableInfo(for entry: ActivityLog.Entry) -> (serial: String, code: String, isIgnored: Bool)? {
        guard let serial = entry.printerSerial,
              let code = entry.issueId.flatMap(HMSCatalog.normalizeCode),
              let session = store.session(serial) else { return nil }
        return (serial, code, session.isIgnored(code))
    }

    private func ignoreFromActivity(_ entry: ActivityLog.Entry, serial: String, code: String, in shownEntries: [ActivityLog.Entry]) {
        let hadFocus = focusedIgnoreEntry == entry.id
        var nextFocusID: UUID?
        if hadFocus {
            let remaining = shownEntries.filter { candidate in
                guard let info = ignorableInfo(for: candidate), !info.isIgnored else { return false }
                return !(info.serial == serial && info.code == code)
            }
            if let currentIndex = shownEntries.firstIndex(where: { $0.id == entry.id }) {
                nextFocusID = remaining.first { candidate in
                    (shownEntries.firstIndex(where: { $0.id == candidate.id }) ?? -1) > currentIndex
                }?.id ?? remaining.last?.id
            } else {
                nextFocusID = remaining.first?.id
            }
        }
        store.ignore(code: code, for: serial)
        guard hadFocus else { return }
        if let nextFocusID {
            focusedIgnoreEntry = nextFocusID
        } else {
            focusedAllFilter = true
        }
    }

    private func eventRow(_ entry: ActivityLog.Entry, showPrinterName: Bool, shownEntries: [ActivityLog.Entry]) -> some View {
        let safePrinter = ActivityLog.redact(entry.printerName)
        let safeSummary = ActivityLog.redact(entry.summary)
        let ignorable = ignorableInfo(for: entry)
        return HStack(alignment: .firstTextBaseline, spacing: 10) {
            Image(systemName: entry.category.symbol)
                .font(.system(size: 11, weight: .semibold))
                .foregroundStyle(categoryTint(entry.category))
                .frame(width: 16)
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    if showPrinterName {
                        Text(verbatim: safePrinter)
                            .font(.system(size: 11.5, weight: .semibold))
                            .foregroundStyle(.secondary)
                    }
                    Text(verbatim: safeSummary)
                        .font(.system(size: 12))
                        .lineLimit(2)
                }
            }
            Spacer(minLength: 8)
            if let ignorable {
                if ignorable.isIgnored {
                    Text("Ignored", comment: "Activity page: this issue code is already ignored for this printer")
                        .font(.system(size: 10.5, weight: .medium))
                        .foregroundStyle(.secondary)
                        .padding(.horizontal, 7)
                        .padding(.vertical, 2)
                        .background(Capsule().fill(Color.primary.opacity(0.07)))
                        .fixedSize()
                } else {
                    Button(String(localized: "Ignore", comment: "Never show this issue's code for this printer")) {
                        ignoreFromActivity(entry, serial: ignorable.serial, code: ignorable.code, in: shownEntries)
                    }
                    .buttonStyle(.link)
                    .font(.system(size: 11, weight: .semibold))
                    .fixedSize()
                    .focused($focusedIgnoreEntry, equals: entry.id)
                    .help("Never show this code for this printer. You can show it again at the bottom of the Printer page.")
                }
            }
            if let outcome = entry.outcome {
                outcomeBadge(outcome)
            }
            Text(verbatim: entry.timestamp.formatted(date: .omitted, time: .standard))
                .font(.system(size: 11, design: .monospaced))
                .foregroundStyle(.tertiary)
                .fixedSize()
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 7)
        .accessibilityElement(children: ignorable?.isIgnored == false ? .contain : .combine)
    }

    private func categoryTint(_ category: ActivityLog.Category) -> Color {
        switch category {
        case .connection: return Palette.tint
        case .job: return Palette.printing
        case .issue: return Palette.paused
        case .camera: return .secondary
        case .action: return Palette.tint
        }
    }

    private func outcomeBadge(_ outcome: ActivityLog.Outcome) -> some View {
        let color: Color
        switch outcome {
        case .applied: color = Palette.accent
        case .sent: color = .secondary
        case .failed: color = Palette.failed
        }
        return Text(outcome.title)
            .font(.system(size: 10.5, weight: .semibold))
            .foregroundStyle(color)
            .padding(.horizontal, 7)
            .padding(.vertical, 2)
            .background(Capsule().fill(color.opacity(0.14)))
            .fixedSize()
    }
}
