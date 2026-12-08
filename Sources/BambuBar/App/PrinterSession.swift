import Foundation
import Observation

/// Which chamber bar a switch moves. `left` is `chamber_light` (the only bar, on a printer that has one).
enum ChamberLight {
    case left, right
    var node: String { self == .left ? "chamber_light" : "chamber_light2" }
}

/// One configured printer: its connection, live status and the commands in flight.
/// `PrinterStore` owns the sessions and handles what spans printers (history, notifications, widgets).
@MainActor
@Observable
final class PrinterSession: Identifiable {
    /// The serial number, which never changes for a session.
    nonisolated let id: String
    var config: PrinterConfig
    private(set) var phase: PrinterConnection.Phase = .idle
    private(set) var status: PrinterStatus?
    /// Commands sent but not yet reflected in a report, so the controls respond immediately.
    private(set) var pendingLeftLight: Bool?
    private(set) var pendingRightLight: Bool?
    private(set) var pendingSpeed: SpeedLevel?
    /// More codes to try if the printer rejects the current one (a slicer may hold an old and a new one).
    var fallbackCodes: [String] = []
    /// False until the first report after connecting, so state already in progress doesn't notify.
    var hasBaseline = false
    /// When the printer last sent anything, to the second ("Updated 3s ago").
    private(set) var lastHeard: Date?
    /// Whether an attempt failed since the printer was last online, or since the connection started: the
    /// attempts that follow are retries, and the widgets show the printer offline through them.
    @ObservationIgnored private(set) var failedSinceOnline = false

    var onPhase: ((PrinterSession, PrinterConnection.Phase) -> Void)?
    var onStatus: ((PrinterSession, PrinterStatus?, PrinterStatus, Bool) -> Void)?
    var onAck: ((PrinterSession, String, Bool, String?) -> Void)?
    var onHeartbeat: ((PrinterSession) -> Void)?

    @ObservationIgnored private let connection = PrinterConnection()
    @ObservationIgnored private let defaults: UserDefaults
    @ObservationIgnored private var demo: DemoDriver?
    @ObservationIgnored private var insecure = false
    @ObservationIgnored private var pendingTask: Task<Void, Never>?
    /// The code the connection is using (with `--connect` it never reaches the Keychain).
    @ObservationIgnored private var activeCode: String?
    /// The printer's camera; streams only while a view shows it.
    @ObservationIgnored private(set) var camera: CameraFeed!

    init(config: PrinterConfig, defaults: UserDefaults = .standard) {
        id = config.serial
        self.config = config
        self.defaults = defaults
        connection.onPhase = { [weak self] phase in self?.phaseChanged(phase) }
        connection.onStatus = { [weak self] status, doc in self?.received(status, canceled: ReportParser.wasCanceled(doc)) }
        connection.onAck = { [weak self] command, ok, reason in
            guard let self else { return }
            if !ok { self.pendingLeftLight = nil; self.pendingRightLight = nil; self.pendingSpeed = nil }
            self.onAck?(self, command, ok, reason)
        }
        connection.onHeartbeat = { [weak self] in
            guard let self else { return }
            // Whole seconds are enough for the label and spare the UI an update per message.
            if self.lastHeard.map({ Date().timeIntervalSince($0) >= 1 }) ?? true { self.lastHeard = Date() }
            self.onHeartbeat?(self)
        }
        camera = CameraFeed(session: self)
    }

    // MARK: - Lifecycle

    func start(accessCode: String, alternatives: [String] = [], insecure: Bool) {
        self.insecure = insecure
        fallbackCodes = alternatives.filter { $0 != accessCode }
        status = nil
        hasBaseline = false
        failedSinceOnline = false
        activeCode = accessCode
        connection.start(config, accessCode: accessCode, insecure: insecure)
    }

    /// Runs a simulated printer instead of a connection (`--demo`).
    func startDemo(_ scenario: DemoDriver.Scenario, variant: Int) {
        let driver = DemoDriver(scenario: scenario, variant: variant)
        driver.onStatus = { [weak self] status, canceled in self?.received(status, canceled: canceled) }
        driver.onPhase = { [weak self] phase in self?.phaseChanged(phase) }
        demo = driver
        driver.start()
    }

    /// Shows a scripted status, as if the printer had reported it (README frames).
    func showDemoStatus(_ status: PrinterStatus) {
        received(status, canceled: false)
    }

    /// Feeds a scripted status through the real session pipeline in unit tests without opening a network socket.
    func showStatusForTests(_ status: PrinterStatus, canceled: Bool = false) {
        received(status, canceled: canceled)
    }

    /// Feeds a scripted connection phase through the real session pipeline in unit tests.
    func showPhaseForTests(_ phase: PrinterConnection.Phase) {
        phaseChanged(phase)
    }

    func stop() {
        camera.stop()
        connection.stop()
        phase = .idle
    }

    func refresh() { connection.refresh() }

    /// Reconnects with the stored code, e.g. after the printer moved to a new IP address.
    func restart() {
        guard demo == nil, let code = Keychain.accessCode(for: config.serial) else { return }
        activeCode = code
        failedSinceOnline = false
        connection.start(config, accessCode: code, insecure: insecure)
        camera.restart()
    }

    // MARK: - Derived

    /// A live status is on hand: connected, or briefly reconnecting after a drop.
    var isOnline: Bool { status != nil && (phase == .online || phase == .connecting) }
    /// The left chamber bar, or the only one.
    var chamberLightOn: Bool { pendingLeftLight ?? status?.chamberLightOn ?? false }
    /// The right chamber bar. Nil when this printer has one bar.
    var chamberLight2On: Bool? {
        guard status?.chamberLight2On != nil || pendingRightLight != nil else { return nil }
        return pendingRightLight ?? status?.chamberLight2On
    }
    var speed: SpeedLevel { pendingSpeed ?? status?.speed ?? .standard }
    var accessCode: String? { Keychain.accessCode(for: config.serial) }
    var isDemo: Bool { demo != nil }
    var cameraTransport: CameraTransport { CameraTransport.forModel(config.modelName) }
    var cameraAccessCode: String? { activeCode ?? accessCode }
    /// The camera appears (and may stream) only with both switches on: Settings → Camera, and this printer's on
    /// the Printer page settings. Off, nothing about it shows: not on the Printer page, in the panel or in the menus.
    var showsCamera: Bool { !isDemo && PrinterStore.shared.cameraEnabled && config.cameraEnabled == true }

    var linkSummary: String {
        switch phase {
        case .idle: return String(localized: "Not connected")
        case .connecting: return String(localized: "Connecting…")
        case .online: return String(localized: "Connected")
        case .offline: return String(localized: "Offline")
        case .unauthorized: return String(localized: "Access code rejected")
        case .certificate: return String(localized: "Certificate not trusted")
        case .localNetworkDenied: return String(localized: "No local network access")
        }
    }

    var linkDetail: String? {
        switch phase {
        case .offline(let reason): return reason
        case .unauthorized: return String(localized: "Check the access code on the printer's screen (Settings → Network) and enter it again.")
        case .certificate(let reason): return String(localized: "The printer's TLS certificate couldn't be verified: \(reason)")
        case .localNetworkDenied: return LocalNetwork.advice
        default: return nil
        }
    }

    /// "Printing · 64%", "Ready", "Offline" — one line for menus and lists.
    var shortState: String {
        guard let s = status, isOnline else { return linkSummary }
        return s.state.isActive ? "\(s.state.title) · \(s.progress)%" : s.stateTitle
    }

    // MARK: - Commands

    func pause() { if let demo { demo.pause() } else { connection.pause() } }
    func resume() { if let demo { demo.resume() } else { connection.resume() } }
    func stopPrint() { if let demo { demo.stop() } else { connection.stopPrint() } }

    func toggleLight(_ light: ChamberLight = .left) {
        switch light {
        case .left:
            let on = !chamberLightOn
            pendingLeftLight = on
            if let demo { demo.setLight(on) } else { connection.setChamberLight(on, node: light.node) }
        case .right:
            let on = !(chamberLight2On ?? false)
            pendingRightLight = on
            if let demo { demo.setRightLight(on) } else { connection.setChamberLight(on, node: light.node) }
        }
        clearPendingSoon()
    }

    func setSpeed(_ level: SpeedLevel) {
        pendingSpeed = level
        if let demo { demo.setSpeed(level) } else { connection.setSpeed(level) }
        clearPendingSoon()
    }

    private func clearPendingSoon() {
        pendingTask?.cancel()
        pendingTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(6))
            guard !Task.isCancelled else { return }
            self?.pendingLeftLight = nil
            self?.pendingRightLight = nil
            self?.pendingSpeed = nil
        }
    }

    // MARK: - Updates

    private func phaseChanged(_ phase: PrinterConnection.Phase) {
        if phase == .unauthorized, !fallbackCodes.isEmpty {
            // Try the slicer's other stored code before telling anyone.
            let next = fallbackCodes.removeFirst()
            Keychain.setAccessCode(next, for: config.serial)
            activeCode = next
            connection.start(config, accessCode: next, insecure: insecure)
            return
        }
        if phase == .online { fallbackCodes = [] }
        switch phase {
        case .online: failedSinceOnline = false
        case .offline, .certificate, .localNetworkDenied: failedSinceOnline = true
        case .idle, .connecting, .unauthorized: break
        }
        self.phase = phase
        onPhase?(self, phase)
        camera.update()
    }

    // MARK: - Dismissed issues

    /// Issues the person has dismissed, with when the printer last reported each. A dismissal lasts while the
    /// printer keeps reporting the issue and ends once it has been gone for `dismissalExpiry`, so a fault that
    /// clears and comes back later shows again, while one that flickers between reports stays hidden.
    @ObservationIgnored private lazy var dismissed: [String: Date] = {
        let raw = defaults.dictionary(forKey: dismissedKey) as? [String: Date] ?? [:]
        return raw.filter { Date().timeIntervalSince($0.value) < Self.dismissalExpiry }
    }()
    private static let dismissalExpiry: TimeInterval = 6 * 3600
    private var dismissedKey: String { "dismissedIssues.\(id)" }

    func dismiss(_ issue: PrinterIssue) {
        dismissed[issue.id] = Date()
        defaults.set(dismissed, forKey: dismissedKey)
        status?.issues.removeAll { $0.id == issue.id }
    }

    /// Hides an issue's code on this printer for good, also after it clears and comes back; the Printer page settings lists
    /// the codes and can show them again.
    func ignore(_ issue: PrinterIssue) {
        let key = HMSCatalog.normalizeCode(issue.id) ?? issue.id
        guard !isIgnored(key) else { return }
        config.ignoredIssues = (config.ignoredIssues ?? []) + [key]
        status?.issues.removeAll { (HMSCatalog.normalizeCode($0.id) ?? $0.id) == key }
    }

    /// Normalizes and ignores an HMS code string (`HMS_XXXX_XXXX_XXXX_XXXX`), even when the issue is not currently active.
    /// Returns true if the code was valid and newly added.
    @discardableResult
    func ignore(code: String) -> Bool {
        guard let normalized = config.ignoreCode(code) else { return false }
        status?.issues.removeAll { (HMSCatalog.normalizeCode($0.id) ?? $0.id) == normalized }
        return true
    }

    /// Shows a code again, right away if the last report has it: the printer only resends its issues when they
    /// change, so an idle one may not report it again for a long time.
    func unignore(_ id: String) {
        let key = HMSCatalog.normalizeCode(id) ?? id
        guard config.unignoreIssue(key) else { return }
        guard status != nil, let issue = lastReported?.issues.first(where: { (HMSCatalog.normalizeCode($0.id) ?? $0.id) == key }), dismissed[issue.id] == nil else { return }
        status?.issues.append(issue)
        status?.issues.sort { $0.severity < $1.severity }
    }

    func isIgnored(_ id: String) -> Bool { config.isIssueIgnored(id) }

    /// Drops ignored and dismissed issues from a report, and notes that the printer still has the dismissed ones.
    private func hideDismissed(_ status: inout PrinterStatus) {
        config.filterIgnoredIssues(in: &status)
        guard !dismissed.isEmpty else { return }
        let now = Date()
        for issue in status.issues where dismissed[issue.id] != nil { dismissed[issue.id] = now }
        dismissed = dismissed.filter { now.timeIntervalSince($0.value) < Self.dismissalExpiry }
        status.issues.removeAll { dismissed[$0.id] != nil }
        // Saving every report would be a write per second while printing; once a minute is plenty.
        if now.timeIntervalSince(lastDismissalSave) > 60 {
            defaults.set(dismissed, forKey: dismissedKey)
            lastDismissalSave = now
        }
    }
    @ObservationIgnored private var lastDismissalSave = Date.distantPast

    /// The last report as parsed, before ignored and dismissed issues are dropped.
    @ObservationIgnored private var lastReported: PrinterStatus?

    private func received(_ reported: PrinterStatus, canceled: Bool) {
        lastReported = reported
        var new = reported
        new.fit(to: config.model)
        hideDismissed(&new)
        let old = status
        status = new
        lastHeard = Date()
        if let light = pendingLeftLight, new.chamberLightOn == light { pendingLeftLight = nil }
        if let light = pendingRightLight, new.chamberLight2On == light { pendingRightLight = nil }
        if let level = pendingSpeed, new.speed == level { pendingSpeed = nil }
        onStatus?(self, old, new, canceled)
        hasBaseline = true
        // A print starting or ending can keep the camera on or let it go (Settings → Camera).
        if old?.state.isActive != new.state.isActive { camera.update() }
    }
}
