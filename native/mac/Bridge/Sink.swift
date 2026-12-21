import Foundation
import CoreMediaIO
import CoreMedia
import CoreVideo

let cameraName = "LiveBackdrop Camera"
let cameraDeviceUID = "6A0C5F1E-2B7D-4C1A-9E3F-5D8B7A6C4E21"
/// See the camera extension: frames starting with this aren't shown.
let standbyMark: [UInt8] = Array("LBSTANDBY".utf8)

private func address(_ selector: Int) -> CMIOObjectPropertyAddress {
    CMIOObjectPropertyAddress(mSelector: CMIOObjectPropertySelector(selector),
                              mScope: CMIOObjectPropertyScope(kCMIOObjectPropertyScopeGlobal),
                              mElement: CMIOObjectPropertyElement(kCMIOObjectPropertyElementMain))
}

private func ids(_ object: CMIOObjectID, _ selector: Int) -> [CMIOObjectID] {
    var addr = address(selector)
    var size: UInt32 = 0
    guard CMIOObjectGetPropertyDataSize(object, &addr, 0, nil, &size) == noErr, size > 0 else { return [] }
    var list = [CMIOObjectID](repeating: 0, count: Int(size) / MemoryLayout<CMIOObjectID>.size)
    var used: UInt32 = 0
    guard CMIOObjectGetPropertyData(object, &addr, 0, nil, size, &used, &list) == noErr else { return [] }
    return Array(list.prefix(Int(used) / MemoryLayout<CMIOObjectID>.size))
}

private func text(_ object: CMIOObjectID, _ selector: Int) -> String? {
    var addr = address(selector)
    var value: Unmanaged<CFString>?
    var used: UInt32 = 0
    let size = UInt32(MemoryLayout<Unmanaged<CFString>?>.size)
    guard CMIOObjectGetPropertyData(object, &addr, 0, nil, size, &used, &value) == noErr, let value else { return nil }
    return value.takeRetainedValue() as String
}

private func number(_ object: CMIOObjectID, _ selector: Int) -> UInt32? {
    var addr = address(selector)
    var value: UInt32 = 0
    var used: UInt32 = 0
    guard CMIOObjectGetPropertyData(object, &addr, 0, nil, UInt32(MemoryLayout<UInt32>.size), &used, &value) == noErr else { return nil }
    return value
}

/// Our camera's CMIO device, if the extension is installed and running.
func findCameraDevice() -> CMIOObjectID? {
    ids(CMIOObjectID(kCMIOObjectSystemObject), kCMIOHardwarePropertyDevices).first { dev in
        text(dev, kCMIODevicePropertyDeviceUID) == cameraDeviceUID || text(dev, kCMIOObjectPropertyName) == cameraName
    }
}

/// 1 when LiveBackdrop Camera is installed and macOS has loaded it.
@_cdecl("lb_camera_installed")
public func lb_camera_installed() -> Int32 { findCameraDevice() == nil ? 0 : 1 }

/// Writes frames into the camera extension's sink stream.
final class CameraSink {
    let width: Int, height: Int, fps: Int
    private let device: CMIOObjectID
    private let stream: CMIOStreamID
    private var queue: CMSimpleQueue
    private var pool: CVPixelBufferPool?
    private var format: CMFormatDescription?
    private let lock = NSLock()
    private var standbyTimer: DispatchSourceTimer?
    private let timerQueue = DispatchQueue(label: "sink.standby")
    /// When the extension last took a frame (it only does while an app is watching).
    fileprivate var lastDrained: UInt64 = 0
    private var countAfterLastWrite: Int32 = 0

    init(width: Int, height: Int, fps: Int) throws {
        self.width = width; self.height = height; self.fps = fps
        guard let dev = findCameraDevice() else {
            throw NSError(domain: "LiveBackdrop", code: 10, userInfo: [NSLocalizedDescriptionKey: "LiveBackdrop Camera isn't installed, or macOS hasn't loaded it yet."])
        }
        // kCMIOStreamPropertyDirection: 0 is a stream the app writes to (the sink).
        guard let sink = ids(dev, kCMIODevicePropertyStreams).first(where: { number($0, kCMIOStreamPropertyDirection) == 0 }) else {
            throw NSError(domain: "LiveBackdrop", code: 11, userInfo: [NSLocalizedDescriptionKey: "LiveBackdrop Camera has no input stream. Reinstall the camera."])
        }
        device = dev
        stream = sink

        var q: Unmanaged<CMSimpleQueue>?
        let me = Unmanaged.passUnretained(SinkBox.shared).toOpaque()
        let r = CMIOStreamCopyBufferQueue(sink, { _, _, refcon in
            // Called when the extension takes a frame from the queue.
            guard let refcon else { return }
            Unmanaged<SinkBox>.fromOpaque(refcon).takeUnretainedValue().drained()
        }, me, &q)
        guard r == noErr, let q else {
            throw NSError(domain: "LiveBackdrop", code: Int(r), userInfo: [NSLocalizedDescriptionKey: "Couldn't connect to LiveBackdrop Camera (\(r))."])
        }
        queue = q.takeRetainedValue()
        let s = CMIODeviceStartStream(dev, sink)
        guard s == noErr else {
            throw NSError(domain: "LiveBackdrop", code: Int(s), userInfo: [NSLocalizedDescriptionKey: "LiveBackdrop Camera wouldn't start (\(s))."])
        }

        let attributes: NSDictionary = [
            kCVPixelBufferWidthKey: width,
            kCVPixelBufferHeightKey: height,
            kCVPixelBufferPixelFormatTypeKey: kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange,
            kCVPixelBufferIOSurfacePropertiesKey: [:] as NSDictionary,
        ]
        CVPixelBufferPoolCreate(kCFAllocatorDefault, nil, attributes, &pool)
        SinkBox.shared.current = self
    }

    /// Copies one NV12 frame (Y plane then interleaved CbCr, rows packed) into a new IOSurface and queues it.
    func write(_ nv12: UnsafePointer<UInt8>, _ w: Int, _ h: Int) -> Int32 {
        lock.lock(); defer { lock.unlock() }
        guard w == width, h == height else { fail("Frame is \(w)×\(h); the camera is \(width)×\(height)."); return -1 }
        return enqueue { y, yStride, uv, uvStride in
            for row in 0..<h { memcpy(y + row * yStride, nv12 + row * w, w) }
            let uvSrc = nv12 + w * h
            for row in 0..<(h / 2) { memcpy(uv + row * uvStride, uvSrc + row * w, w) }
        }
    }

    /// Something to show is no longer coming: keep the extension's queue moving with
    /// marked frames it doesn't show, so watching is still noticed.
    func standby(_ on: Bool) {
        lock.lock(); defer { lock.unlock() }
        standbyTimer?.cancel()
        standbyTimer = nil
        guard on else { return }
        let t = DispatchSource.makeTimerSource(queue: timerQueue)
        t.schedule(deadline: .now(), repeating: .milliseconds(200))
        t.setEventHandler { [weak self] in self?.writeStandby() }
        t.resume()
        standbyTimer = t
    }

    private func writeStandby() {
        lock.lock(); defer { lock.unlock() }
        _ = enqueue { y, yStride, uv, uvStride in
            memset(y, 16, yStride * self.height)
            for i in 0..<standbyMark.count { y[i] = standbyMark[i] }
            memset(uv, 128, uvStride * self.height / 2)
        }
    }

    /// Must hold `lock`.
    private func enqueue(_ fill: (UnsafeMutablePointer<UInt8>, Int, UnsafeMutablePointer<UInt8>, Int) -> Void) -> Int32 {
        // Full: nobody is reading (no app is watching). Drop it.
        let count = CMSimpleQueueGetCount(queue)
        if count < countAfterLastWrite { lastDrained = nowNanos() }
        if count >= CMSimpleQueueGetCapacity(queue) { countAfterLastWrite = count; return 0 }
        guard let pool else { fail("No buffer pool."); return -1 }
        var pbOut: CVPixelBuffer?
        guard CVPixelBufferPoolCreatePixelBuffer(kCFAllocatorDefault, pool, &pbOut) == kCVReturnSuccess, let pb = pbOut else {
            fail("Out of frame buffers."); return -1
        }
        CVPixelBufferLockBaseAddress(pb, [])
        if let y = CVPixelBufferGetBaseAddressOfPlane(pb, 0), let uv = CVPixelBufferGetBaseAddressOfPlane(pb, 1) {
            fill(y.assumingMemoryBound(to: UInt8.self), CVPixelBufferGetBytesPerRowOfPlane(pb, 0),
                 uv.assumingMemoryBound(to: UInt8.self), CVPixelBufferGetBytesPerRowOfPlane(pb, 1))
        }
        CVPixelBufferUnlockBaseAddress(pb, [])
        CVBufferSetAttachment(pb, kCVImageBufferYCbCrMatrixKey, kCVImageBufferYCbCrMatrix_ITU_R_601_4, .shouldPropagate)
        CVBufferSetAttachment(pb, kCVImageBufferColorPrimariesKey, kCVImageBufferColorPrimaries_ITU_R_709_2, .shouldPropagate)
        CVBufferSetAttachment(pb, kCVImageBufferTransferFunctionKey, kCVImageBufferTransferFunction_ITU_R_709_2, .shouldPropagate)

        if format == nil {
            CMVideoFormatDescriptionCreateForImageBuffer(allocator: kCFAllocatorDefault, imageBuffer: pb, formatDescriptionOut: &format)
        }
        guard let format else { fail("No format."); return -1 }
        var timing = CMSampleTimingInfo(duration: CMTime(value: 1, timescale: CMTimeScale(fps)),
                                        presentationTimeStamp: CMClockGetTime(CMClockGetHostTimeClock()),
                                        decodeTimeStamp: .invalid)
        var sbOut: CMSampleBuffer?
        guard CMSampleBufferCreateReadyWithImageBuffer(allocator: kCFAllocatorDefault, imageBuffer: pb, formatDescription: format,
                                                       sampleTiming: &timing, sampleBufferOut: &sbOut) == noErr, let sb = sbOut else {
            fail("Couldn't make a sample buffer."); return -1
        }
        // The queue holds a retained reference; the extension releases it.
        let element = Unmanaged.passRetained(sb).toOpaque()
        if CMSimpleQueueEnqueue(queue, element: element) != noErr {
            Unmanaged<CMSampleBuffer>.fromOpaque(element).release()
        }
        countAfterLastWrite = CMSimpleQueueGetCount(queue)
        return 0
    }

    func close() {
        standby(false)
        lock.lock(); defer { lock.unlock() }
        CMIODeviceStopStream(device, stream)
        if SinkBox.shared.current === self { SinkBox.shared.current = nil }
    }
}

/// The queue's callback can outlive a sink; this stays.
final class SinkBox {
    static let shared = SinkBox()
    weak var current: CameraSink?
    func drained() { current?.lastDrained = nowNanos() }
}

@_cdecl("lb_sink_open")
public func lb_sink_open(_ width: Int32, _ height: Int32, _ fps: Int32) -> UnsafeMutableRawPointer? {
    do { return retain(try CameraSink(width: Int(width), height: Int(height), fps: Int(max(1, fps)))) }
    catch { fail(error.localizedDescription); return nil }
}

/// NV12 as the C# side makes it: Y rows then CbCr rows, both `width` bytes wide.
@_cdecl("lb_sink_write_nv12")
public func lb_sink_write_nv12(_ handle: UnsafeMutableRawPointer?, _ nv12: UnsafePointer<UInt8>?, _ width: Int32, _ height: Int32) -> Int32 {
    guard let s = object(handle, CameraSink.self), let nv12 else { fail("Bad arguments."); return -1 }
    return s.write(nv12, Int(width), Int(height))
}

@_cdecl("lb_sink_standby")
public func lb_sink_standby(_ handle: UnsafeMutableRawPointer?, _ on: Int32) {
    object(handle, CameraSink.self)?.standby(on != 0)
}

/// Milliseconds since an app last took a frame, or -1 if none has.
@_cdecl("lb_sink_watched_ms_ago")
public func lb_sink_watched_ms_ago(_ handle: UnsafeMutableRawPointer?) -> Int64 {
    guard let s = object(handle, CameraSink.self), s.lastDrained > 0 else { return -1 }
    return Int64((nowNanos() - s.lastDrained) / 1_000_000)
}

@_cdecl("lb_sink_close")
public func lb_sink_close(_ handle: UnsafeMutableRawPointer?) {
    object(handle, CameraSink.self)?.close()
    release(handle)
}
