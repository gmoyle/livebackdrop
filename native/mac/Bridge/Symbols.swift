import AppKit

/// Draws an SF Symbol as a black-on-clear PNG (a template the app tints to the current theme),
/// at `pointSize` and `scale` (2 for Retina). Returns the PNG's length in bytes; writes it to `buf`
/// when `capacity` is large enough (call once with capacity 0 to learn the size). 0: no such symbol.
@_cdecl("lb_symbol_png")
public func lb_symbol_png(_ name: UnsafePointer<CChar>, _ pointSize: Double, _ weight: Int32, _ scale: Double,
                          _ buf: UnsafeMutablePointer<UInt8>?, _ capacity: Int32) -> Int32 {
    let weights: [NSFont.Weight] = [.ultraLight, .thin, .light, .regular, .medium, .semibold, .bold, .heavy, .black]
    let w = weights[max(0, min(weights.count - 1, Int(weight)))]
    guard let base = NSImage(systemSymbolName: String(cString: name), accessibilityDescription: nil),
          let image = base.withSymbolConfiguration(.init(pointSize: CGFloat(pointSize), weight: w)) else { return 0 }
    let size = image.size
    let pxW = Int((size.width * scale).rounded(.up)), pxH = Int((size.height * scale).rounded(.up))
    guard pxW > 0, pxH > 0,
          let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: pxW, pixelsHigh: pxH, bitsPerSample: 8,
                                     samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB,
                                     bytesPerRow: 0, bitsPerPixel: 0) else { return 0 }
    rep.size = size
    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)
    image.isTemplate = true
    // A template symbol draws in the label colour; black keeps the mask exact.
    NSColor.black.set()
    image.draw(in: NSRect(origin: .zero, size: size), from: .zero, operation: .sourceOver, fraction: 1)
    NSRect(origin: .zero, size: size).fill(using: .sourceIn)
    NSGraphicsContext.restoreGraphicsState()
    guard let png = rep.representation(using: .png, properties: [:]) else { return 0 }
    if let buf, capacity >= Int32(png.count) { png.copyBytes(to: buf, count: png.count) }
    return Int32(png.count)
}
