import Foundation
import AVFoundation
import CoreMedia

private func videoDevices() -> [AVCaptureDevice] {
    var types: [AVCaptureDevice.DeviceType] = [.builtInWideAngleCamera]
    if #available(macOS 14.0, *) {
        types += [.external, .continuityCamera, .deskViewCamera]
    } else {
        types += [.externalUnknown]
    }
    return AVCaptureDevice.DiscoverySession(deviceTypes: types, mediaType: .video, position: .unspecified).devices
}

/// The Mac's cameras as JSON: [{"id": uniqueID, "name": …, "model": …}], without our own.
@_cdecl("lb_cameras_json")
public func lb_cameras_json(_ buf: UnsafeMutablePointer<CChar>?, _ capacity: Int32) -> Int32 {
    let list = videoDevices()
        .filter { $0.localizedName != "LiveBackdrop Camera" }
        .map { ["id": $0.uniqueID, "name": $0.localizedName, "model": $0.modelID] }
    let data = (try? JSONSerialization.data(withJSONObject: list)) ?? Data("[]".utf8)
    return copyOut(String(decoding: data, as: UTF8.self), buf, capacity)
}

/// 0 not asked yet, 1 restricted, 2 denied, 3 allowed.
@_cdecl("lb_camera_authorization")
public func lb_camera_authorization() -> Int32 {
    switch AVCaptureDevice.authorizationStatus(for: .video) {
    case .notDetermined: return 0
    case .restricted: return 1
    case .denied: return 2
    case .authorized: return 3
    @unknown default: return 2
    }
}

public typealias LbBoolCallback = @convention(c) (UnsafeMutableRawPointer?, Int32) -> Void

/// Asks for camera access (shows macOS's prompt the first time); calls back with 1 if allowed.
@_cdecl("lb_camera_request")
public func lb_camera_request(_ callback: LbBoolCallback, _ context: UnsafeMutableRawPointer?) {
    AVCaptureDevice.requestAccess(for: .video) { granted in callback(context, granted ? 1 : 0) }
}

/// Called with each frame: context, BGRA pixels, width, height, bytes per row.
public typealias LbFrameCallback = @convention(c) (UnsafeMutableRawPointer?, UnsafePointer<UInt8>?, Int32, Int32, Int32) -> Void
/// Called once if the camera stops by itself: context, message.
public typealias LbStoppedCallback = @convention(c) (UnsafeMutableRawPointer?, UnsafePointer<CChar>?) -> Void

final class Capture: NSObject, AVCaptureVideoDataOutputSampleBufferDelegate {
    let session = AVCaptureSession()
    let queue = DispatchQueue(label: "capture", qos: .userInteractive)
    let onFrame: LbFrameCallback
    let onStopped: LbStoppedCallback
    let context: UnsafeMutableRawPointer?
    var observers: [NSObjectProtocol] = []

    init(onFrame: @escaping LbFrameCallback, onStopped: @escaping LbStoppedCallback, context: UnsafeMutableRawPointer?) {
        self.onFrame = onFrame
        self.onStopped = onStopped
        self.context = context
    }

    func start(deviceID: String, width: Int, height: Int, fps: Int) throws {
        guard let device = AVCaptureDevice(uniqueID: deviceID) else {
            throw NSError(domain: "LiveBackdrop", code: 1, userInfo: [NSLocalizedDescriptionKey: "The camera isn't connected."])
        }
        let input = try AVCaptureDeviceInput(device: device)
        session.beginConfiguration()
        guard session.canAddInput(input) else {
            session.commitConfiguration()
            throw NSError(domain: "LiveBackdrop", code: 2, userInfo: [NSLocalizedDescriptionKey: "The camera can't be opened (is another app using it exclusively?)."])
        }
        session.addInput(input)

        // The smallest format that still covers the size we need, at the frame rate we need.
        if let format = bestFormat(device, width: width, height: height, fps: fps) {
            do {
                try device.lockForConfiguration()
                device.activeFormat = format
                let duration = CMTime(value: 1, timescale: CMTimeScale(fps))
                if format.videoSupportedFrameRateRanges.contains(where: { $0.minFrameDuration <= duration && duration <= $0.maxFrameDuration }) {
                    device.activeVideoMinFrameDuration = duration
                    device.activeVideoMaxFrameDuration = duration
                }
                device.unlockForConfiguration()
            } catch { /* keep the camera's default format */ }
        }

        let output = AVCaptureVideoDataOutput()
        output.videoSettings = [kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA]
        output.alwaysDiscardsLateVideoFrames = true
        output.setSampleBufferDelegate(self, queue: queue)
        guard session.canAddOutput(output) else {
            session.commitConfiguration()
            throw NSError(domain: "LiveBackdrop", code: 3, userInfo: [NSLocalizedDescriptionKey: "The camera's video can't be read."])
        }
        session.addOutput(output)
        session.commitConfiguration()

        let nc = NotificationCenter.default
        observers.append(nc.addObserver(forName: .AVCaptureSessionRuntimeError, object: session, queue: nil) { [weak self] n in
            let e = n.userInfo?[AVCaptureSessionErrorKey] as? NSError
            self?.stopped(e?.localizedDescription ?? "The camera stopped.")
        })
        observers.append(nc.addObserver(forName: .AVCaptureDeviceWasDisconnected, object: device, queue: nil) { [weak self] _ in
            self?.stopped("The camera was disconnected.")
        })
        session.startRunning()
    }

    private var reported = false
    private func stopped(_ message: String) {
        queue.async {
            if self.reported { return }
            self.reported = true
            message.withCString { self.onStopped(self.context, $0) }
        }
    }

    private func bestFormat(_ device: AVCaptureDevice, width: Int, height: Int, fps: Int) -> AVCaptureDevice.Format? {
        let candidates = device.formats.filter { f in
            f.videoSupportedFrameRateRanges.contains { $0.maxFrameRate >= Double(fps) - 0.5 }
        }
        func area(_ f: AVCaptureDevice.Format) -> Int {
            let d = CMVideoFormatDescriptionGetDimensions(f.formatDescription)
            return Int(d.width) * Int(d.height)
        }
        func covers(_ f: AVCaptureDevice.Format) -> Bool {
            let d = CMVideoFormatDescriptionGetDimensions(f.formatDescription)
            // Covering the target after cropping to its shape.
            let scale = max(Double(width) / Double(d.width), Double(height) / Double(d.height))
            return scale <= 1.0
        }
        let big = candidates.filter(covers)
        return big.min(by: { area($0) < area($1) }) ?? candidates.max(by: { area($0) < area($1) })
    }

    func stop() {
        observers.forEach { NotificationCenter.default.removeObserver($0) }
        observers.removeAll()
        session.stopRunning()
        // Wait for a frame in progress, so the C# side can free its context afterwards.
        queue.sync {}
    }

    func captureOutput(_ output: AVCaptureOutput, didOutput sampleBuffer: CMSampleBuffer, from connection: AVCaptureConnection) {
        guard let pb = CMSampleBufferGetImageBuffer(sampleBuffer) else { return }
        CVPixelBufferLockBaseAddress(pb, .readOnly)
        defer { CVPixelBufferUnlockBaseAddress(pb, .readOnly) }
        guard let base = CVPixelBufferGetBaseAddress(pb) else { return }
        onFrame(context, base.assumingMemoryBound(to: UInt8.self),
                Int32(CVPixelBufferGetWidth(pb)), Int32(CVPixelBufferGetHeight(pb)), Int32(CVPixelBufferGetBytesPerRow(pb)))
    }
}

/// Opens a camera by unique ID. Frames arrive on a capture thread until lb_capture_close.
@_cdecl("lb_capture_open")
public func lb_capture_open(_ deviceID: UnsafePointer<CChar>?, _ width: Int32, _ height: Int32, _ fps: Int32,
                            _ onFrame: LbFrameCallback, _ onStopped: LbStoppedCallback,
                            _ context: UnsafeMutableRawPointer?) -> UnsafeMutableRawPointer? {
    guard let id = string(deviceID) else { fail("No camera given."); return nil }
    let c = Capture(onFrame: onFrame, onStopped: onStopped, context: context)
    do {
        try c.start(deviceID: id, width: Int(width), height: Int(height), fps: Int(max(1, fps)))
        return retain(c)
    } catch {
        fail(error.localizedDescription)
        return nil
    }
}

/// Stops the camera. No callback runs after this returns.
@_cdecl("lb_capture_close")
public func lb_capture_close(_ handle: UnsafeMutableRawPointer?) {
    object(handle, Capture.self)?.stop()
    release(handle)
}
