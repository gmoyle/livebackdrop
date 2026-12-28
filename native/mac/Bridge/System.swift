import Foundation
import Carbon
import CoreGraphics
import ServiceManagement

// ---- Global hotkeys (Carbon: no Accessibility permission needed) ----------

public typealias LbHotkeyCallback = @convention(c) (Int32) -> Void
private var hotkeyCallback: LbHotkeyCallback?
private var hotkeyRefs: [Int32: EventHotKeyRef] = [:]
private var handlerInstalled = false
private let signature: OSType = 0x4C42_484B // 'LBHK'

/// Sets what's called (on the main thread) when a registered hotkey is pressed.
@_cdecl("lb_hotkeys_set_callback")
public func lb_hotkeys_set_callback(_ callback: LbHotkeyCallback?) {
    hotkeyCallback = callback
    guard !handlerInstalled else { return }
    var spec = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
    InstallEventHandler(GetApplicationEventTarget(), { _, event, _ in
        var id = EventHotKeyID()
        GetEventParameter(event, EventParamName(kEventParamDirectObject), EventParamType(typeEventHotKeyID), nil,
                          MemoryLayout<EventHotKeyID>.size, nil, &id)
        hotkeyCallback?(Int32(id.id))
        return noErr
    }, 1, &spec, nil, nil)
    handlerInstalled = true
}

/// keyCode is a Mac virtual key code (kVK_…); modifiers are Carbon's (cmdKey, optionKey, controlKey, shiftKey).
/// Returns 0, or -1 if another app already has the combination.
@_cdecl("lb_hotkey_register")
public func lb_hotkey_register(_ id: Int32, _ keyCode: Int32, _ modifiers: Int32) -> Int32 {
    lb_hotkey_unregister(id)
    var ref: EventHotKeyRef?
    let r = RegisterEventHotKey(UInt32(keyCode), UInt32(modifiers), EventHotKeyID(signature: signature, id: UInt32(id)),
                                GetApplicationEventTarget(), 0, &ref)
    guard r == noErr, let ref else { fail("That shortcut is taken (\(r))."); return -1 }
    hotkeyRefs[id] = ref
    return 0
}

@_cdecl("lb_hotkey_unregister")
public func lb_hotkey_unregister(_ id: Int32) {
    if let ref = hotkeyRefs.removeValue(forKey: id) { UnregisterEventHotKey(ref) }
}

// ---- Open at login -------------------------------------------------------

/// 1 on, 0 off, 2 waiting for approval in System Settings.
@_cdecl("lb_login_item_status")
public func lb_login_item_status() -> Int32 {
    switch SMAppService.mainApp.status {
    case .enabled: return 1
    case .requiresApproval: return 2
    default: return 0
    }
}

@_cdecl("lb_login_item_set")
public func lb_login_item_set(_ on: Int32) -> Int32 {
    do {
        if on != 0 { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() }
        return 0
    } catch {
        fail(error.localizedDescription)
        return -1
    }
}

/// Where System Settings' window is on screen (top-left origin, points), so the approval guide
/// can sit beside it. Window positions need no permission; their titles aren't read. 0 if none.
@_cdecl("lb_settings_window")
public func lb_settings_window(_ x: UnsafeMutablePointer<Double>, _ y: UnsafeMutablePointer<Double>,
                               _ w: UnsafeMutablePointer<Double>, _ h: UnsafeMutablePointer<Double>) -> Int32 {
    guard let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] else { return 0 }
    let windows = list.filter {
        ($0[kCGWindowOwnerName as String] as? String) == "System Settings" && ($0[kCGWindowLayer as String] as? Int) == 0
    }
    var best: CGRect? = nil
    for win in windows {
        guard let b = win[kCGWindowBounds as String] as? [String: Any], let r = CGRect(dictionaryRepresentation: b as CFDictionary) else { continue }
        if best == nil || r.width * r.height > best!.width * best!.height { best = r }
    }
    guard let r = best else { return 0 }
    x.pointee = r.origin.x; y.pointee = r.origin.y; w.pointee = r.width; h.pointee = r.height
    return 1
}
