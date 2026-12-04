import AppKit
import Foundation

/// Keeps one MQTT session to the printer alive: connects, re-requests a full report, merges the deltas
/// into a status, and reconnects with back-off when the printer drops off the network or the Mac sleeps.
@MainActor
final class PrinterConnection {
    enum Phase: Equatable {
        case idle
        case connecting
        case online
        case offline(String)
        case unauthorized
        case certificate(String)
        /// macOS keeps Bambu Bar off the local network; retried, so it reconnects once access is turned on.
        case localNetworkDenied
    }

    var onPhase: ((Phase) -> Void)?
    var onStatus: ((PrinterStatus, ReportDocument) -> Void)?
    /// Any message from the printer, changed or not.
    var onHeartbeat: (() -> Void)?
    /// A command acknowledgement: command name, success, reason.
    var onAck: ((String, Bool, String?) -> Void)?

    private(set) var phase: Phase = .idle {
        didSet { if phase != oldValue { onPhase?(phase) } }
    }

    private var config: PrinterConfig?
    private var accessCode = ""
    private var insecure = false
    private var client: MQTTClient?
    private var document = ReportDocument()
    private var lastStatus: PrinterStatus?
    private var lastMessage = Date.distantPast
    private var lastPushall = Date.distantPast
    private var attempt = 0
    private var retry: Timer?
    private var watchdog: Timer?
    private var sequence = 0
    private var observers: [NSObjectProtocol] = []

    init() {
        let center = NSWorkspace.shared.notificationCenter
        observers.append(center.addObserver(forName: NSWorkspace.didWakeNotification, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.reconnectSoon(after: 2) }
        })
        observers.append(center.addObserver(forName: NSWorkspace.willSleepNotification, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.suspend() }
        })
    }

    func start(_ config: PrinterConfig, accessCode: String, insecure: Bool = false) {
        stop()
        self.config = config
        self.accessCode = accessCode
        self.insecure = insecure
        attempt = 0
        open()
        watchdog = Timer.scheduledTimer(withTimeInterval: 10, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.checkHealth() }
        }
    }

    func stop() {
        retry?.invalidate()
        watchdog?.invalidate()
        retry = nil
        watchdog = nil
        closeClient()
        config = nil
        lastStatus = nil
        document.reset()
        phase = .idle
    }

    /// Asks for a full report now (after wake, or when the person clicks refresh).
    func refresh() {
        if phase == .online { requestFullReport() } else if config != nil { reconnectSoon(after: 0) }
    }

    // MARK: - Commands

    func pause() { sendPrint(["command": "pause"]) }
    func resume() { sendPrint(["command": "resume"]) }
    func stopPrint() { sendPrint(["command": "stop"]) }
    func setSpeed(_ level: SpeedLevel) { sendPrint(["command": "print_speed", "param": "\(level.rawValue)"]) }

    /// `chamber_light` is the light every model exposes (the chamber bar, the left bar on an H2, or the camera LED
    /// on the A series). `chamber_light2` is the right bar, and only an H2 has it.
    func setChamberLight(_ on: Bool, node: String = "chamber_light") {
        sendLight(node, on ? "on" : "off")
    }

    static func lightCommandPayload(node: String, mode: String) -> [String: Any] {
        ["system": ["command": "ledctrl", "led_node": node, "led_mode": mode,
                    "led_on_time": 500, "led_off_time": 500, "loop_times": 1, "interval_time": 1000]]
    }

    private func sendLight(_ node: String, _ mode: String) {
        send(Self.lightCommandPayload(node: node, mode: mode), key: "system")
    }

    private func sendPrint(_ body: [String: Any]) { send(["print": body], key: "print") }

    private func send(_ message: [String: Any], key: String) {
        guard let config, let client, phase == .online else { return }
        sequence += 1
        var message = message
        if var body = message[key] as? [String: Any] {
            body["sequence_id"] = "\(sequence)"
            message[key] = body
        }
        guard let data = try? JSONSerialization.data(withJSONObject: message) else { return }
        client.publish("device/\(config.serial)/request", payload: data)
    }

    // MARK: - Session

    private func open() {
        guard let config else { return }
        closeClient()
        phase = .connecting
        // The watchdog measures silence from here, so it doesn't cut off an attempt that's still connecting.
        lastMessage = Date()
        let endpoint = config.endpoint
        let client = MQTTClient(.init(host: endpoint.host, port: endpoint.port, password: accessCode, serial: config.serial,
                                      insecure: insecure))
        client.onEvent = { [weak self, weak client] event in
            MainActor.assumeIsolated {
                guard let self, let client, client === self.client else { return }
                self.handle(event)
            }
        }
        self.client = client
        client.connect()
    }

    private func closeClient() {
        client?.onEvent = nil
        client?.disconnect()
        client = nil
    }

    private func handle(_ event: MQTTClient.Event) {
        guard let config else { return }
        switch event {
        case .connected:
            lastMessage = Date()
            client?.subscribe("device/\(config.serial)/report")
            sendRaw(["info": ["sequence_id": "0", "command": "get_version"]])
            requestFullReport()
            // Stay "connecting" until the first report arrives, so a silent broker doesn't look online.
        case .message(_, let payload):
            lastMessage = Date()
            onHeartbeat?()
            guard let json = Self.decode(payload) else { return }
            if let ack = Self.commandAck(from: json) {
                onAck?(ack.command, ack.ok, ack.reason)
            }
            guard document.apply(json) else { return }
            guard document.hasFullReport || document.print["gcode_state"] != nil else { return }
            if phase != .online {
                // Back-off resets only once the printer is really talking, not on a CONNACK alone.
                attempt = 0
                phase = .online
            }
            publishStatus()
        case .disconnected(let failure):
            client = nil
            switch failure {
            case .refused(let code) where code == 4 || code == 5:
                // A wrong access code won't fix itself; wait for the person to change it.
                phase = .unauthorized
                return
            case .certificate(let reason):
                // A certificate that doesn't check out won't fix itself either; don't keep sending it the code.
                phase = .certificate(reason)
                return
            case .unreachable(let reason):
                phase = .offline(reason)
            case .localNetworkDenied:
                phase = .localNetworkDenied
            case .timedOut:
                phase = .offline(String(localized: "The printer stopped answering."))
            case .closed, .malformed, .refused:
                phase = .offline(String(localized: "The connection to the printer closed."))
            }
            scheduleReconnect()
        }
    }

    private func publishStatus() {
        var status = ReportParser.status(from: document, hms: HMSCatalog.shared, serial: config?.serial)
        if let last = lastStatus {
            // Keep the timestamp the remaining time was measured at, so the ETA doesn't drift between reports.
            var same = status
            same.updatedAt = last.updatedAt
            if same == last { return }
            if status.remainingMinutes == last.remainingMinutes && status.progress == last.progress && status.state == last.state {
                status.updatedAt = last.updatedAt
            }
        }
        lastStatus = status
        onStatus?(status, document)
    }

    private func requestFullReport() {
        lastPushall = Date()
        sendRaw(["pushing": ["sequence_id": "0", "command": "pushall"]])
    }

    private func sendRaw(_ message: [String: Any]) {
        guard let config, let client, let data = try? JSONSerialization.data(withJSONObject: message) else { return }
        client.publish("device/\(config.serial)/request", payload: data)
    }

    private func checkHealth() {
        guard config != nil else { return }
        let silence = Date().timeIntervalSince(lastMessage)
        switch phase {
        case .online:
            if silence > 95 {
                phase = .offline(String(localized: "The printer stopped sending updates."))
                reconnectSoon(after: 0)
            } else if silence > 60 || Date().timeIntervalSince(lastPushall) > 300 {
                requestFullReport()
            }
        case .connecting:
            if client != nil, silence > 25 { reconnectSoon(after: 0) }
        default:
            break
        }
    }

    private func scheduleReconnect() {
        let delays: [TimeInterval] = [2, 4, 8, 15, 30]
        let delay = delays[min(attempt, delays.count - 1)]
        attempt += 1
        reconnectSoon(after: delay)
    }

    private func reconnectSoon(after delay: TimeInterval) {
        guard config != nil else { return }
        retry?.invalidate()
        retry = Timer.scheduledTimer(withTimeInterval: delay, repeats: false) { [weak self] _ in
            MainActor.assumeIsolated { self?.open() }
        }
    }

    private func suspend() {
        retry?.invalidate()
        closeClient()
    }

    /// Extracts a command acknowledgement from either the `print` or `system` section of a printer report.
    static func commandAck(from json: [String: Any]) -> (command: String, ok: Bool, reason: String?)? {
        for section in ["print", "system"] {
            guard let body = json[section] as? [String: Any],
                  let command = body["command"] as? String,
                  command != "push_status",
                  let result = body["result"] as? String else { continue }
            return (command, result.lowercased() == "success", body["reason"] as? String)
        }
        return nil
    }

    /// Some firmware sends bytes that aren't valid UTF-8; fall back to Latin-1 rather than drop the report.
    private static func decode(_ data: Data) -> [String: Any]? {
        if let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any] { return json }
        guard let text = String(data: data, encoding: .isoLatin1), let utf8 = text.data(using: .utf8) else { return nil }
        return try? JSONSerialization.jsonObject(with: utf8) as? [String: Any]
    }
}
