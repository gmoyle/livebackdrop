// libLiveBackdropMac: the Mac APIs the C# app needs, behind a plain C interface
// (every export is @_cdecl, and takes and returns only numbers and pointers).
//
// Conventions: functions that can fail return a negative number or a null
// handle and leave a message for lb_last_error. Handles are retained Swift
// objects; each has a matching *_close. Strings are UTF-8.

import Foundation

private let errorLock = NSLock()
private var lastError = ""

func fail(_ message: String) {
    errorLock.lock(); lastError = message; errorLock.unlock()
}

/// Copies the last error message into `buf` (NUL-terminated); returns its full length in bytes.
@_cdecl("lb_last_error")
public func lb_last_error(_ buf: UnsafeMutablePointer<CChar>?, _ capacity: Int32) -> Int32 {
    errorLock.lock(); let s = lastError; errorLock.unlock()
    return copyOut(s, buf, capacity)
}

@_cdecl("lb_version")
public func lb_version() -> Int32 { 1 }

func copyOut(_ s: String, _ buf: UnsafeMutablePointer<CChar>?, _ capacity: Int32) -> Int32 {
    let bytes = Array(s.utf8)
    if let buf, capacity > 0 {
        let n = min(bytes.count, Int(capacity) - 1)
        buf.withMemoryRebound(to: UInt8.self, capacity: Int(capacity)) { d in
            for i in 0..<n { d[i] = bytes[i] }
            d[n] = 0
        }
    }
    return Int32(bytes.count)
}

func string(_ p: UnsafePointer<CChar>?) -> String? { p.map { String(cString: $0) } }

func retain(_ o: AnyObject) -> UnsafeMutableRawPointer { Unmanaged.passRetained(o).toOpaque() }
func object<T: AnyObject>(_ p: UnsafeMutableRawPointer?, _ type: T.Type) -> T? {
    p.map { Unmanaged<T>.fromOpaque($0).takeUnretainedValue() }
}
func release(_ p: UnsafeMutableRawPointer?) {
    if let p { Unmanaged<AnyObject>.fromOpaque(p).release() }
}

func nowNanos() -> UInt64 { DispatchTime.now().uptimeNanoseconds }
