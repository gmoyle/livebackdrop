import Foundation
import CoreMediaIO
import CoreGraphics
import CoreText
import IOKit.audio
import os.log

let log = OSLog(subsystem: "io.github.gmoyle.livebackdrop.camera", category: "camera")

/// Must match the app: BGRA → NV12, BT.601 limited range, 1280×720 at 30 fps.
enum CameraFormat {
    static let width: Int32 = 1280
    static let height: Int32 = 720
    static let fps: Int32 = 30
    static let pixelFormat = kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange
    static let name = "LiveBackdrop Camera"
    /// Fixed so apps remember the camera between restarts and updates.
    static let deviceID = UUID(uuidString: "6A0C5F1E-2B7D-4C1A-9E3F-5D8B7A6C4E21")!
    static let sourceID = UUID(uuidString: "0B9E4D7A-3C21-4F6E-8A5B-1D2C3E4F5A61")!
    static let sinkID = UUID(uuidString: "C4D3E2F1-A0B9-4C8D-9E7F-6A5B4C3D2E19")!
}

/// The app's "I'm here, nothing to show yet" frames start with this in the luma
/// plane (luma 0 never occurs in real limited-range video). They keep the queue
/// moving so the app can tell it's watched, and aren't shown.
let standbyMark: [UInt8] = Array("LBSTANDBY".utf8)

final class ProviderSource: NSObject, CMIOExtensionProviderSource {
    private(set) var provider: CMIOExtensionProvider!
    private var deviceSource: DeviceSource!

    init(clientQueue: DispatchQueue?) {
        super.init()
        provider = CMIOExtensionProvider(source: self, clientQueue: clientQueue)
        deviceSource = DeviceSource(localizedName: CameraFormat.name)
        do { try provider.addDevice(deviceSource.device) }
        catch { fatalError("Couldn't add the camera: \(error.localizedDescription)") }
    }

    func connect(to client: CMIOExtensionClient) throws {}
    func disconnect(from client: CMIOExtensionClient) {}

    var availableProperties: Set<CMIOExtensionProperty> { [.providerManufacturer] }

    func providerProperties(forProperties properties: Set<CMIOExtensionProperty>) throws -> CMIOExtensionProviderProperties {
        let p = CMIOExtensionProviderProperties(dictionary: [:])
        if properties.contains(.providerManufacturer) { p.manufacturer = "LiveBackdrop" }
        return p
    }

    func setProviderProperties(_ providerProperties: CMIOExtensionProviderProperties) throws {}
}

final class DeviceSource: NSObject, CMIOExtensionDeviceSource {
    private(set) var device: CMIOExtensionDevice!
    private var source: StreamSource!
    private var sink: SinkSource!

    private let queue = DispatchQueue(label: "camera", qos: .userInteractive)
    private var videoDescription: CMFormatDescription!
    private var pool: CVPixelBufferPool!
    private var placeholder: CVPixelBuffer?

    // All on `queue`.
    private var watchers = 0
    private var sinkClient: CMIOExtensionClient?
    private var consuming = false
    private var lastForwarded: UInt64 = 0
    private var timer: DispatchSourceTimer?

    init(localizedName: String) {
        super.init()
        device = CMIOExtensionDevice(localizedName: localizedName, deviceID: CameraFormat.deviceID, legacyDeviceID: nil, source: self)

        CMVideoFormatDescriptionCreate(allocator: kCFAllocatorDefault, codecType: CameraFormat.pixelFormat,
                                       width: CameraFormat.width, height: CameraFormat.height,
                                       extensions: nil, formatDescriptionOut: &videoDescription)
        let attributes: NSDictionary = [
            kCVPixelBufferWidthKey: CameraFormat.width,
            kCVPixelBufferHeightKey: CameraFormat.height,
            kCVPixelBufferPixelFormatTypeKey: CameraFormat.pixelFormat,
            kCVPixelBufferIOSurfacePropertiesKey: [:] as NSDictionary,
        ]
        CVPixelBufferPoolCreate(kCFAllocatorDefault, nil, attributes, &pool)

        let frame = CMTime(value: 1, timescale: CameraFormat.fps)
        let format = CMIOExtensionStreamFormat(formatDescription: videoDescription, maxFrameDuration: frame, minFrameDuration: frame, validFrameDurations: nil)
        source = StreamSource(localizedName: "LiveBackdrop", streamID: CameraFormat.sourceID, format: format, device: self)
        sink = SinkSource(localizedName: "LiveBackdrop input", streamID: CameraFormat.sinkID, format: format, device: self)
        do {
            try device.addStream(source.stream)
            try device.addStream(sink.stream)
        } catch { fatalError("Couldn't add the camera's streams: \(error.localizedDescription)") }
    }

    var availableProperties: Set<CMIOExtensionProperty> { [.deviceTransportType, .deviceModel] }

    func deviceProperties(forProperties properties: Set<CMIOExtensionProperty>) throws -> CMIOExtensionDeviceProperties {
        let p = CMIOExtensionDeviceProperties(dictionary: [:])
        if properties.contains(.deviceTransportType) { p.transportType = kIOAudioDeviceTransportTypeVirtual }
        if properties.contains(.deviceModel) { p.model = "LiveBackdrop Camera" }
        return p
    }

    func setDeviceProperties(_ deviceProperties: CMIOExtensionDeviceProperties) throws {}

    // ---- An app watching (source stream) ----------------------------------

    func sourceStarted() {
        queue.async {
            self.watchers += 1
            if self.watchers == 1 {
                os_log(.info, log: log, "An app started watching")
                self.lastForwarded = 0
                self.startPlaceholderTimer()
                self.consume()
            }
        }
    }

    func sourceStopped() {
        queue.async {
            self.watchers = max(0, self.watchers - 1)
            if self.watchers == 0 {
                os_log(.info, log: log, "No app is watching")
                self.timer?.cancel()
                self.timer = nil
            }
        }
    }

    /// Shows the placeholder whenever the app hasn't sent anything for a moment.
    private func startPlaceholderTimer() {
        let t = DispatchSource.makeTimerSource(queue: queue)
        t.schedule(deadline: .now(), repeating: 1.0 / Double(CameraFormat.fps), leeway: .milliseconds(2))
        t.setEventHandler { [weak self] in
            guard let self else { return }
            let now = DispatchTime.now().uptimeNanoseconds
            if now - self.lastForwarded > 500_000_000 { self.sendPlaceholder(now) }
        }
        t.resume()
        timer = t
    }

    private func sendPlaceholder(_ now: UInt64) {
        if placeholder == nil { placeholder = makePlaceholder() }
        guard let pb = placeholder else { return }
        var timing = CMSampleTimingInfo(duration: CMTime(value: 1, timescale: CameraFormat.fps),
                                        presentationTimeStamp: CMClockGetTime(CMClockGetHostTimeClock()),
                                        decodeTimeStamp: .invalid)
        var sbuf: CMSampleBuffer?
        let err = CMSampleBufferCreateForImageBuffer(allocator: kCFAllocatorDefault, imageBuffer: pb, dataReady: true,
                                                     makeDataReadyCallback: nil, refcon: nil, formatDescription: videoDescription,
                                                     sampleTiming: &timing, sampleBufferOut: &sbuf)
        if err == noErr, let sbuf { source.stream.send(sbuf, discontinuity: [], hostTimeInNanoseconds: now) }
    }

    /// Dark grey with a line of text, drawn straight into the luma plane.
    private func makePlaceholder() -> CVPixelBuffer? {
        var pb: CVPixelBuffer?
        guard CVPixelBufferPoolCreatePixelBuffer(kCFAllocatorDefault, pool, &pb) == kCVReturnSuccess, let pb else { return nil }
        CVPixelBufferLockBaseAddress(pb, [])
        defer { CVPixelBufferUnlockBaseAddress(pb, []) }
        let w = Int(CameraFormat.width), h = Int(CameraFormat.height)
        if let uv = CVPixelBufferGetBaseAddressOfPlane(pb, 1) {
            memset(uv, 128, CVPixelBufferGetBytesPerRowOfPlane(pb, 1) * h / 2)
        }
        guard let y = CVPixelBufferGetBaseAddressOfPlane(pb, 0),
              let ctx = CGContext(data: y, width: w, height: h, bitsPerComponent: 8,
                                  bytesPerRow: CVPixelBufferGetBytesPerRowOfPlane(pb, 0),
                                  space: CGColorSpaceCreateDeviceGray(), bitmapInfo: CGImageAlphaInfo.none.rawValue)
        else { return pb }
        ctx.setFillColor(gray: 34.0 / 255, alpha: 1)
        ctx.fill(CGRect(x: 0, y: 0, width: w, height: h))
        let font = CTFontCreateWithName("Helvetica Neue" as CFString, 34, nil)
        let text = NSAttributedString(string: "Starting LiveBackdrop…", attributes: [
            NSAttributedString.Key(kCTFontAttributeName as String): font,
            NSAttributedString.Key(kCTForegroundColorAttributeName as String): CGColor(gray: 200.0 / 255, alpha: 1),
        ])
        let line = CTLineCreateWithAttributedString(text)
        let bounds = CTLineGetBoundsWithOptions(line, [])
        ctx.textPosition = CGPoint(x: (CGFloat(w) - bounds.width) / 2, y: (CGFloat(h) - bounds.height) / 2)
        CTLineDraw(line, ctx)
        return pb
    }

    // ---- The app's frames (sink stream) -----------------------------------

    func sinkStarted(client: CMIOExtensionClient?) {
        queue.async {
            os_log(.info, log: log, "The app connected")
            self.sinkClient = client
            self.consume()
        }
    }

    func sinkStopped() {
        queue.async {
            os_log(.info, log: log, "The app disconnected")
            self.sinkClient = nil
            self.lastForwarded = 0
        }
    }

    /// Takes the app's frames one at a time, only while an app is watching.
    private func consume() {
        guard !consuming, watchers > 0, let client = sinkClient else { return }
        consuming = true
        sink.stream.consumeSampleBuffer(from: client) { [weak self] sbuf, sequence, _, _, error in
            guard let self else { return }
            self.queue.async {
                self.consuming = false
                if let sbuf {
                    let now = DispatchTime.now().uptimeNanoseconds
                    self.sink.stream.notifyScheduledOutputChanged(CMIOExtensionScheduledOutput(sequenceNumber: sequence, hostTimeInNanoseconds: now))
                    if self.watchers > 0 && !isStandby(sbuf) {
                        self.lastForwarded = now
                        self.source.stream.send(sbuf, discontinuity: [], hostTimeInNanoseconds: now)
                    }
                    self.consume()
                } else {
                    // Nothing came (or the app went away mid-frame): try again shortly rather than spin.
                    if let error { os_log(.debug, log: log, "No frame: %{public}@", error.localizedDescription) }
                    self.queue.asyncAfter(deadline: .now() + 0.01) { self.consume() }
                }
            }
        }
    }
}

private func isStandby(_ sbuf: CMSampleBuffer) -> Bool {
    guard let pb = CMSampleBufferGetImageBuffer(sbuf) else { return true }
    CVPixelBufferLockBaseAddress(pb, .readOnly)
    defer { CVPixelBufferUnlockBaseAddress(pb, .readOnly) }
    guard let y = CVPixelBufferGetBaseAddressOfPlane(pb, 0) else { return true }
    let p = y.assumingMemoryBound(to: UInt8.self)
    for i in 0..<standbyMark.count where p[i] != standbyMark[i] { return false }
    return true
}

final class StreamSource: NSObject, CMIOExtensionStreamSource {
    private(set) var stream: CMIOExtensionStream!
    private unowned let deviceSource: DeviceSource
    private let format: CMIOExtensionStreamFormat

    init(localizedName: String, streamID: UUID, format: CMIOExtensionStreamFormat, device: DeviceSource) {
        self.deviceSource = device
        self.format = format
        super.init()
        stream = CMIOExtensionStream(localizedName: localizedName, streamID: streamID, direction: .source, clockType: .hostTime, source: self)
    }

    var formats: [CMIOExtensionStreamFormat] { [format] }
    var activeFormatIndex: Int = 0

    var availableProperties: Set<CMIOExtensionProperty> { [.streamActiveFormatIndex, .streamFrameDuration] }

    func streamProperties(forProperties properties: Set<CMIOExtensionProperty>) throws -> CMIOExtensionStreamProperties {
        let p = CMIOExtensionStreamProperties(dictionary: [:])
        if properties.contains(.streamActiveFormatIndex) { p.activeFormatIndex = 0 }
        if properties.contains(.streamFrameDuration) { p.frameDuration = CMTime(value: 1, timescale: CameraFormat.fps) }
        return p
    }

    func setStreamProperties(_ streamProperties: CMIOExtensionStreamProperties) throws {
        if let i = streamProperties.activeFormatIndex { activeFormatIndex = i }
    }

    func authorizedToStartStream(for client: CMIOExtensionClient) -> Bool { true }
    func startStream() throws { deviceSource.sourceStarted() }
    func stopStream() throws { deviceSource.sourceStopped() }
}

final class SinkSource: NSObject, CMIOExtensionStreamSource {
    private(set) var stream: CMIOExtensionStream!
    private unowned let deviceSource: DeviceSource
    private let format: CMIOExtensionStreamFormat
    private var client: CMIOExtensionClient?

    init(localizedName: String, streamID: UUID, format: CMIOExtensionStreamFormat, device: DeviceSource) {
        self.deviceSource = device
        self.format = format
        super.init()
        stream = CMIOExtensionStream(localizedName: localizedName, streamID: streamID, direction: .sink, clockType: .hostTime, source: self)
    }

    var formats: [CMIOExtensionStreamFormat] { [format] }
    var activeFormatIndex: Int = 0

    var availableProperties: Set<CMIOExtensionProperty> {
        [.streamActiveFormatIndex, .streamFrameDuration, .streamSinkBufferQueueSize,
         .streamSinkBuffersRequiredForStartup, .streamSinkBufferUnderrunCount, .streamSinkEndOfData]
    }

    func streamProperties(forProperties properties: Set<CMIOExtensionProperty>) throws -> CMIOExtensionStreamProperties {
        let p = CMIOExtensionStreamProperties(dictionary: [:])
        if properties.contains(.streamActiveFormatIndex) { p.activeFormatIndex = 0 }
        if properties.contains(.streamFrameDuration) { p.frameDuration = CMTime(value: 1, timescale: CameraFormat.fps) }
        // One frame in flight: the lowest latency, and the queue fills (so the
        // app knows) as soon as nobody is reading.
        if properties.contains(.streamSinkBufferQueueSize) { p.sinkBufferQueueSize = 1 }
        if properties.contains(.streamSinkBuffersRequiredForStartup) { p.sinkBuffersRequiredForStartup = 1 }
        return p
    }

    func setStreamProperties(_ streamProperties: CMIOExtensionStreamProperties) throws {
        if let i = streamProperties.activeFormatIndex { activeFormatIndex = i }
    }

    func authorizedToStartStream(for client: CMIOExtensionClient) -> Bool {
        self.client = client
        return true
    }

    func startStream() throws { deviceSource.sinkStarted(client: client) }
    func stopStream() throws { deviceSource.sinkStopped() }
}
