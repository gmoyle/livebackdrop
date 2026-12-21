import Foundation
import Security
import CryptoKit

/// Saved passwords and keys are sealed with AES-GCM under one key that lives
/// in the login Keychain, readable only by LiveBackdrop.
private let service = "io.github.gmoyle.livebackdrop"
private let account = "settings-key"
private let keyLock = NSLock()
private var cachedKey: SymmetricKey?

private func settingsKey() throws -> SymmetricKey {
    keyLock.lock(); defer { keyLock.unlock() }
    if let cachedKey { return cachedKey }
    let query: [String: Any] = [
        kSecClass as String: kSecClassGenericPassword,
        kSecAttrService as String: service,
        kSecAttrAccount as String: account,
        kSecReturnData as String: true,
        kSecMatchLimit as String: kSecMatchLimitOne,
    ]
    var item: CFTypeRef?
    let found = SecItemCopyMatching(query as CFDictionary, &item)
    if found == errSecSuccess, let data = item as? Data, data.count == 32 {
        cachedKey = SymmetricKey(data: data)
        return cachedKey!
    }
    guard found == errSecItemNotFound else {
        throw NSError(domain: NSOSStatusErrorDomain, code: Int(found), userInfo: [NSLocalizedDescriptionKey: "The Keychain refused (\(found))."])
    }
    let key = SymmetricKey(size: .bits256)
    let data = key.withUnsafeBytes { Data($0) }
    let add: [String: Any] = [
        kSecClass as String: kSecClassGenericPassword,
        kSecAttrService as String: service,
        kSecAttrAccount as String: account,
        kSecAttrLabel as String: "LiveBackdrop settings key",
        kSecAttrAccessible as String: kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly,
        kSecValueData as String: data,
    ]
    let added = SecItemAdd(add as CFDictionary, nil)
    guard added == errSecSuccess else {
        throw NSError(domain: NSOSStatusErrorDomain, code: Int(added), userInfo: [NSLocalizedDescriptionKey: "Couldn't save to the Keychain (\(added))."])
    }
    cachedKey = key
    return key
}

private func transform(_ input: UnsafePointer<UInt8>?, _ length: Int32, _ output: UnsafeMutablePointer<UInt8>?, _ capacity: Int32,
                       _ f: (Data, SymmetricKey) throws -> Data) -> Int32 {
    do {
        let data = input.map { Data(bytes: $0, count: Int(length)) } ?? Data()
        let result = try f(data, try settingsKey())
        if let output, Int(capacity) >= result.count { result.copyBytes(to: output, count: result.count) }
        return Int32(result.count)
    } catch {
        fail(error.localizedDescription)
        return -1
    }
}

/// Seals bytes. Returns the sealed length (call again with a big enough buffer), or -1.
@_cdecl("lb_secret_seal")
public func lb_secret_seal(_ input: UnsafePointer<UInt8>?, _ length: Int32, _ output: UnsafeMutablePointer<UInt8>?, _ capacity: Int32) -> Int32 {
    transform(input, length, output, capacity) { data, key in try AES.GCM.seal(data, using: key).combined! }
}

/// Opens what lb_secret_seal made. Returns the length, or -1 (wrong key, or tampered).
@_cdecl("lb_secret_open")
public func lb_secret_open(_ input: UnsafePointer<UInt8>?, _ length: Int32, _ output: UnsafeMutablePointer<UInt8>?, _ capacity: Int32) -> Int32 {
    transform(input, length, output, capacity) { data, key in try AES.GCM.open(AES.GCM.SealedBox(combined: data), using: key) }
}
