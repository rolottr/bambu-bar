import Foundation
@preconcurrency import UserNotifications

/// Posts print notifications (finished, failed, paused, errors) and routes banner clicks/actions back to the store.
final class Notifier: NSObject, UNUserNotificationCenterDelegate {
    static let hmsIssueCategoryIdentifier = "bambubar.hms-issue"
    static let ignoreActionIdentifier = "ignore"
    static let serialUserInfoKey = "printerSerial"
    static let issueIDUserInfoKey = "issueID"
    static let hmsCodeUserInfoKey = "hmsCode"

    /// Local-only metadata attached to issue notifications for banner actions and smart tap navigation.
    struct IssuePayload: Equatable, Sendable {
        let serial: String
        let issueID: String
        /// Canonical `HMS_XXXX_XXXX_XXXX_XXXX` code when the issue is an ignorable HMS alert; `nil` for print errors.
        let hmsCode: String?

        init(serial: String, issueID: String) {
            self.serial = serial
            self.issueID = issueID
            self.hmsCode = HMSCatalog.normalizeCode(issueID)
        }
    }

    @MainActor var onIgnoreIssue: ((String, String) -> Void)?
    @MainActor var onOpenIssue: ((String, String) -> Void)?
    @MainActor var onOpenDefault: (() -> Void)?
    /// Optional test interceptor: when set, `post` delivers notification requests here instead of `UNUserNotificationCenter`.
    @MainActor var onPost: ((String, String, String, IssuePayload?) -> Void)?

    private var center: UNUserNotificationCenter? {
        // Notification Center needs a real app bundle; developer runs from a bare binary skip it.
        Bundle.main.bundleURL.pathExtension == "app" ? UNUserNotificationCenter.current() : nil
    }

    override init() {
        super.init()
        if let center {
            center.delegate = self
            center.setNotificationCategories([Self.makeHMSIssueCategory()])
        }
    }

    static func makeHMSIssueCategory() -> UNNotificationCategory {
        let ignore = UNNotificationAction(
            identifier: ignoreActionIdentifier,
            title: String(localized: "Ignore This Alert", comment: "Notification action button to permanently ignore an HMS alert for this printer"),
            options: []
        )
        return UNNotificationCategory(
            identifier: hmsIssueCategoryIdentifier,
            actions: [ignore],
            intentIdentifiers: [],
            options: []
        )
    }

    static func makeContent(title: String, body: String, issue: IssuePayload? = nil) -> UNMutableNotificationContent {
        let content = UNMutableNotificationContent()
        content.title = title
        content.body = body
        content.sound = .default
        content.threadIdentifier = "printer"
        if let issue {
            var info: [AnyHashable: Any] = [
                serialUserInfoKey: issue.serial,
                issueIDUserInfoKey: issue.issueID,
            ]
            if let canonical = issue.hmsCode {
                content.subtitle = canonical
                content.categoryIdentifier = hmsIssueCategoryIdentifier
                info[hmsCodeUserInfoKey] = canonical
            }
            content.userInfo = info
        }
        return content
    }

    func requestAuthorization() {
        center?.requestAuthorization(options: [.alert, .sound]) { _, _ in }
    }

    @MainActor
    func post(title: String, body: String, id: String, issue: IssuePayload? = nil) {
        if let onPost {
            onPost(title, body, id, issue)
            return
        }
        guard let center else { return }
        center.getNotificationSettings { settings in
            let send = {
                let content = Self.makeContent(title: title, body: body, issue: issue)
                // Same id replaces the previous one of its kind instead of piling up.
                center.add(UNNotificationRequest(identifier: "bambubar.\(id)", content: content, trigger: nil))
            }
            switch settings.authorizationStatus {
            case .authorized, .provisional: send()
            case .notDetermined:
                center.requestAuthorization(options: [.alert, .sound]) { granted, _ in if granted { send() } }
            default: break
            }
        }
    }

    @MainActor
    func handleResponse(actionIdentifier: String, userInfo: [AnyHashable: Any]) {
        if actionIdentifier == Self.ignoreActionIdentifier {
            guard let serial = userInfo[Self.serialUserInfoKey] as? String,
                  !serial.isEmpty,
                  let rawCode = (userInfo[Self.hmsCodeUserInfoKey] as? String) ?? (userInfo[Self.issueIDUserInfoKey] as? String),
                  let canonical = HMSCatalog.normalizeCode(rawCode) else { return }
            onIgnoreIssue?(serial, canonical)
            return
        }
        guard actionIdentifier == UNNotificationDefaultActionIdentifier else { return }
        if let serial = userInfo[Self.serialUserInfoKey] as? String,
           !serial.isEmpty,
           let issueID = userInfo[Self.issueIDUserInfoKey] as? String,
           !issueID.isEmpty {
            onOpenIssue?(serial, issueID)
        } else {
            onOpenDefault?()
        }
    }

    // Show banners even while the app's own window is in front.
    func userNotificationCenter(_ center: UNUserNotificationCenter, willPresent notification: UNNotification,
                                withCompletionHandler completionHandler: @escaping (UNNotificationPresentationOptions) -> Void) {
        completionHandler([.banner, .sound])
    }

    func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse,
                                withCompletionHandler completionHandler: @escaping () -> Void) {
        let action = response.actionIdentifier
        let userInfo = response.notification.request.content.userInfo
        DispatchQueue.main.async { [weak self] in
            MainActor.assumeIsolated {
                self?.handleResponse(actionIdentifier: action, userInfo: userInfo)
            }
        }
        completionHandler()
    }
}
