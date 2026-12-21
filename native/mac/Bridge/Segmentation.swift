import Foundation
import Vision
import Accelerate
import CoreVideo

/// macOS's own person finder (Vision), the same one FaceTime's effects use.
/// Runs on the Neural Engine on Apple Silicon; nothing to download.
final class PersonSegmenter {
    let request = VNGeneratePersonSegmentationRequest()
    // A sequence handler keeps state between frames, which steadies the edges in video.
    let handler = VNSequenceRequestHandler()

    init(quality: Int32) {
        request.qualityLevel = quality <= 0 ? .fast : quality == 1 ? .balanced : .accurate
        request.outputPixelFormat = kCVPixelFormatType_OneComponent8
    }

    func run(_ bgra: UnsafeMutableRawPointer, _ width: Int, _ height: Int, _ stride: Int,
             _ mask: UnsafeMutablePointer<UInt8>, _ maskWidth: Int, _ maskHeight: Int) throws {
        var input: CVPixelBuffer?
        // Wraps the caller's pixels; nothing is copied here.
        let r = CVPixelBufferCreateWithBytes(kCFAllocatorDefault, width, height, kCVPixelFormatType_32BGRA,
                                             bgra, stride, nil, nil, nil, &input)
        guard r == kCVReturnSuccess, let input else {
            throw NSError(domain: "LiveBackdrop", code: Int(r), userInfo: [NSLocalizedDescriptionKey: "Couldn't wrap the frame (\(r))."])
        }
        try handler.perform([request], on: input)
        guard let result = request.results?.first?.pixelBuffer else {
            mask.update(repeating: 0, count: maskWidth * maskHeight)
            return
        }
        CVPixelBufferLockBaseAddress(result, .readOnly)
        defer { CVPixelBufferUnlockBaseAddress(result, .readOnly) }
        var src = vImage_Buffer(data: CVPixelBufferGetBaseAddress(result),
                                height: vImagePixelCount(CVPixelBufferGetHeight(result)),
                                width: vImagePixelCount(CVPixelBufferGetWidth(result)),
                                rowBytes: CVPixelBufferGetBytesPerRow(result))
        var dst = vImage_Buffer(data: mask, height: vImagePixelCount(maskHeight), width: vImagePixelCount(maskWidth), rowBytes: maskWidth)
        if src.width == dst.width && src.height == dst.height {
            for y in 0..<maskHeight {
                memcpy(mask + y * maskWidth, src.data + y * src.rowBytes, maskWidth)
            }
        } else {
            let e = vImageScale_Planar8(&src, &dst, nil, vImage_Flags(kvImageHighQualityResampling))
            if e != kvImageNoError {
                throw NSError(domain: "LiveBackdrop", code: e, userInfo: [NSLocalizedDescriptionKey: "Couldn't scale the mask (\(e))."])
            }
        }
    }
}

/// quality: 0 fast, 1 balanced, 2 accurate.
@_cdecl("lb_segmenter_create")
public func lb_segmenter_create(_ quality: Int32) -> UnsafeMutableRawPointer? { retain(PersonSegmenter(quality: quality)) }

/// Person coverage (0–255) for a BGRA frame, scaled into a mask of the size given. Returns 0, or -1 on error.
@_cdecl("lb_segmenter_run")
public func lb_segmenter_run(_ handle: UnsafeMutableRawPointer?, _ bgra: UnsafeMutableRawPointer?, _ width: Int32, _ height: Int32, _ stride: Int32,
                             _ mask: UnsafeMutablePointer<UInt8>?, _ maskWidth: Int32, _ maskHeight: Int32) -> Int32 {
    guard let s = object(handle, PersonSegmenter.self), let bgra, let mask else { fail("Bad arguments."); return -1 }
    do {
        try autoreleasepool {
            try s.run(bgra, Int(width), Int(height), Int(stride), mask, Int(maskWidth), Int(maskHeight))
        }
        return 0
    } catch {
        fail(error.localizedDescription)
        return -1
    }
}

@_cdecl("lb_segmenter_close")
public func lb_segmenter_close(_ handle: UnsafeMutableRawPointer?) { release(handle) }
