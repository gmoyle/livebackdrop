import Foundation
import SystemExtensions

/// Called with: context, result (0 done, 1 waiting for the user's approval in
/// System Settings, 2 done after a restart, -1 failed), message.
public typealias LbResultCallback = @convention(c) (UnsafeMutableRawPointer?, Int32, UnsafePointer<CChar>?) -> Void

final class ExtensionRequest: NSObject, OSSystemExtensionRequestDelegate {
    static var pending: Set<ExtensionRequest> = []
    let callback: LbResultCallback
    let context: UnsafeMutableRawPointer?
    /// Set when the same camera is already on, so the request was stopped on purpose.
    var alreadyInstalled = false

    init(callback: @escaping LbResultCallback, context: UnsafeMutableRawPointer?) {
        self.callback = callback
        self.context = context
    }

    func report(_ code: Int32, _ message: String) {
        message.withCString { callback(context, code, $0) }
    }

    /// Replace only a different version, or one macOS is removing (its app was moved or deleted).
    /// Replacing the same version again leaves the old copy "waiting to uninstall on reboot" each
    /// time, and running apps stop seeing the camera until they're reopened.
    func request(_ request: OSSystemExtensionRequest, actionForReplacingExtension existing: OSSystemExtensionProperties,
                 withExtension ext: OSSystemExtensionProperties) -> OSSystemExtensionRequest.ReplacementAction {
        let same = existing.bundleVersion == ext.bundleVersion && existing.bundleShortVersion == ext.bundleShortVersion
        if same && existing.isEnabled && !existing.isUninstalling && !existing.isAwaitingUserApproval {
            alreadyInstalled = true
            return .cancel
        }
        return .replace
    }

    func requestNeedsUserApproval(_ request: OSSystemExtensionRequest) {
        report(1, "Allow LiveBackdrop Camera in System Settings → General → Login Items & Extensions → Camera Extensions.")
    }

    func request(_ request: OSSystemExtensionRequest, didFinishWithResult result: OSSystemExtensionRequest.Result) {
        report(result == .willCompleteAfterReboot ? 2 : 0, result == .willCompleteAfterReboot ? "Restart your Mac to finish." : "Done.")
        Self.pending.remove(self)
    }

    func request(_ request: OSSystemExtensionRequest, didFailWithError error: Error) {
        let e = error as NSError
        if alreadyInstalled {
            report(0, "LiveBackdrop Camera is already on.")
            Self.pending.remove(self)
            return
        }
        var message = e.localizedDescription
        if e.domain == OSSystemExtensionErrorDomain, let code = OSSystemExtensionError.Code(rawValue: e.code) {
            switch code {
            case .unsupportedParentBundleLocation: message = "Move LiveBackdrop to the Applications folder first, then try again."
            case .codeSignatureInvalid, .validationFailed: message = "macOS rejected the camera's signature. Download LiveBackdrop again from its Releases page."
            case .authorizationRequired, .requestCanceled: message = "The camera wasn't allowed."
            default: break
            }
        }
        report(-1, message)
        Self.pending.remove(self)
    }
}

private func submit(activate: Bool, _ callback: @escaping LbResultCallback, _ context: UnsafeMutableRawPointer?) {
    let id = Bundle.main.object(forInfoDictionaryKey: "LBCameraExtensionIdentifier") as? String ?? ""
    let delegate = ExtensionRequest(callback: callback, context: context)
    guard !id.isEmpty else { delegate.report(-1, "This copy of LiveBackdrop doesn't include the camera."); return }
    DispatchQueue.main.async {
        let request = activate
            ? OSSystemExtensionRequest.activationRequest(forExtensionWithIdentifier: id, queue: .main)
            : OSSystemExtensionRequest.deactivationRequest(forExtensionWithIdentifier: id, queue: .main)
        request.delegate = delegate
        ExtensionRequest.pending.insert(delegate)
        OSSystemExtensionManager.shared.submitRequest(request)
    }
}

/// Installs (or updates) LiveBackdrop Camera. The app must be in /Applications.
@_cdecl("lb_camera_install")
public func lb_camera_install(_ callback: LbResultCallback, _ context: UnsafeMutableRawPointer?) {
    submit(activate: true, callback, context)
}

@_cdecl("lb_camera_uninstall")
public func lb_camera_uninstall(_ callback: LbResultCallback, _ context: UnsafeMutableRawPointer?) {
    submit(activate: false, callback, context)
}
