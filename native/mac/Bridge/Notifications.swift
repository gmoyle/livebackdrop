import Foundation
import UserNotifications

/// Shows a notification (Notification Center), asking permission the first time.
@_cdecl("lb_notify")
public func lb_notify(_ title: UnsafePointer<CChar>?, _ body: UnsafePointer<CChar>?) {
    let t = string(title) ?? "LiveBackdrop", b = string(body) ?? ""
    let center = UNUserNotificationCenter.current()
    center.requestAuthorization(options: [.alert]) { granted, _ in
        guard granted else { return }
        let content = UNMutableNotificationContent()
        content.title = t
        content.body = b
        center.add(UNNotificationRequest(identifier: UUID().uuidString, content: content, trigger: nil))
    }
}
