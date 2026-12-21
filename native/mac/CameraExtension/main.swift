// LiveBackdrop Camera: the virtual camera meeting apps see on the Mac.
//
// A CoreMedia I/O camera extension (a system extension, the only kind of
// virtual camera macOS still loads). It has one device with two streams:
// a *source* stream that meeting apps read, and a *sink* stream that the
// LiveBackdrop app writes finished frames into. Frames from the sink are
// passed straight to the source; the pixel buffers are IOSurfaces, so
// nothing is copied on the way.
//
// While no frames come in (the app isn't running, or is starting up) the
// source shows a placeholder. The extension only reads the sink while an app
// is watching, which is how LiveBackdrop knows it's being watched: its queue
// stops draining when nobody is.

import Foundation
import CoreMediaIO

let providerSource = ProviderSource(clientQueue: nil)
CMIOExtensionProvider.startService(provider: providerSource.provider)
CFRunLoopRun()
