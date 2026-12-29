LiveBackdrop for Mac
====================

LiveBackdrop runs on Apple Silicon Macs (M1 or newer) with macOS 13 Ventura
or later. It has the same main features as the Windows version, with
[some differences](#whats-different-from-windows). It lives in the **menu bar**, not the Dock, and macOS's own
person finder cuts you out.

![LiveBackdrop on a Mac: cameras and backgrounds on the left, the live preview in the middle, and the Look settings on the right](images/mac-main-window.png)

*Before LiveBackdrop Camera is installed. The person is AI-generated and the lake is a drawing, standing in for a webcam and a live camera.*

Installing
----------

1. Download `LiveBackdrop-vX.Y.Z-osx-arm64.zip` from
   [Releases](https://github.com/gmoyle/livebackdrop/releases/latest) and unzip it.
2. Drag **LiveBackdrop** into **Applications**. macOS only adds cameras from
   apps in Applications.
3. Open it. The setup walks you through these steps:
   * **Add LiveBackdrop Camera.** macOS asks you to allow it once: System
     Settings › General › Login Items & Extensions › Camera Extensions, then
     switch LiveBackdrop on.
   * **Allow camera access** when macOS asks, so LiveBackdrop can see your own camera.
   * **Pick your camera and the background.**

   To add more later, click **+**. LiveBackdrop offers to search for cameras, or you choose one yourself:

   ![Adding a camera on a Mac: search for it, or choose it yourself](images/mac-add-camera.png)
4. In Zoom, Teams, Meet, FaceTime, Photo Booth or any app, choose
   **LiveBackdrop Camera**.

To update, download the new zip and drag LiveBackdrop over the old copy in
Applications. Your settings and pictures are kept. LiveBackdrop tells you once
when a new version is out. It doesn't replace itself, because macOS ties its
approval of the camera to the copy in Applications.

To remove it, open **Settings** › **Remove**, then drag the app to the Bin.

What's different from Windows
-----------------------------

| | Mac |
|---|---|
| Main camera | Any camera macOS sees: built-in, USB, capture cards, and your iPhone as a Continuity Camera. A network or Wyze camera works too. |
| Finding you | **Built into macOS** (Vision, on the Neural Engine; nothing to download), or the same downloadable model as on Windows, run through Core ML. Choose in Settings › Camera. |
| Updates | LiveBackdrop tells you about a new version, and you replace the app yourself (see [Installing](#installing)). |
| Speed | The faster fixed picture sizes added to the Windows version in 0.8.2 aren't in the Mac version. They only concern the downloadable model. |
| Output | 1280 × 720 at 15, 24 or 30 fps. |
| Hotkeys | **⌃⌥1…9** background, **⌃⌥0** the backup, **⌃⌥R** cut-out on or off, **⌃⌥B** be right back. No Accessibility permission is needed. |
| Passwords | Encrypted with a key kept in your login Keychain. |
| Start at login | Settings › General › "Open LiveBackdrop when you log in" (System Settings › Login Items shows it). |
| Which app is watching | macOS doesn't say which app has the camera open, only that one does. On-demand start and stop work the same way. |

How it's built
--------------

The Mac app uses the same C# engine as Windows (`LiveBackdrop.Core`) and the
same controller (`LiveBackdrop.Host`). Only the parts that have to be native
are written in Swift:

```
LiveBackdrop.app/Contents/
  MacOS/LiveBackdrop                 .NET 8 app, Avalonia UI (src/LiveBackdrop.Mac)
  MacOS/libLiveBackdropMac.dylib     Swift: cameras (AVFoundation), Vision, the camera
                                     sink, Keychain, hotkeys, login item, notifications
                                     (native/mac/Bridge, a plain C interface)
  MacOS/ffmpeg, go2rtc               network cameras, files, Wyze
  Library/SystemExtensions/
    io.github.gmoyle.livebackdrop.camera.systemextension
                                     Swift: the CoreMediaIO camera extension
                                     (native/mac/CameraExtension)
```

**The camera extension** publishes "LiveBackdrop Camera" with two streams.
Meeting apps read the *source* stream. The app writes finished frames (NV12,
1280 × 720) into the *sink* stream, through shared memory (IOSurfaces), so frames aren't copied between processes. The
extension only reads from the sink while an app is watching. The app learns
that from how fast its queue empties, so on-demand mode works as on Windows.
In standby the app sends a tiny marker frame five times a second, which the
extension doesn't show. When no frames arrive, the camera shows "Starting
LiveBackdrop…" instead of a frozen picture.

**Why this design?** Several options were weighed:

* **All Swift (SwiftUI app).** The most "native" choice, but it would mean
  rewriting and maintaining a second copy of the whole engine: compositing,
  empty-room keying, daylight loop, recovery, Wyze. Every feature would then
  have to be built twice.
* **.NET's own macOS bindings** (`net8.0-macos`). These tie the build to
  specific Xcode versions, and CoreMediaIO extensions aren't covered anyway.
* **Swift app with the engine compiled to a native library (NativeAOT).** It
  works, but the whole UI would still be new code. The UI isn't where the
  performance is.
* **Electron.** A large runtime, and it would still need native code for the camera.
* **Chosen: C# engine + Avalonia UI + a thin Swift layer.** One engine for
  both platforms. Swift is used only where Apple requires it (camera
  extension) or where it's clearly better (Vision, AVFoundation). On Apple
  Silicon the CPU and GPU share memory, so the CPU compositor is already
  fast. The Windows GPU path (Direct3D) isn't needed.

Building
--------

On a Mac with Xcode (or the Command Line Tools) and the .NET 8 SDK:

```bash
scripts/fetch-redist-mac.sh       # go2rtc and ffmpeg, hash-checked
scripts/build-mac.sh              # artifacts/mac/LiveBackdrop.app and a zip
dotnet test tests/LiveBackdrop.Mac.Tests   # windows (headless) + the Swift layer
```

Unsigned builds are signed "ad hoc". They run, but macOS won't add the camera
extension unless you turn off System Integrity Protection and run
`systemextensionsctl developer on`. For a build that works on any Mac, sign it as below.

The `build` workflow does all of this on a `macos-15` runner for every push.
It also starts the app to check it launches. The `release` workflow publishes the zip with each Release.

Signing and notarisation (Apple Developer account)
--------------------------------------------------

A camera extension must be signed with a **Developer ID** and **notarised**,
and installing one needs a provisioning profile. Once these secrets are in the
repository, CI signs and notarises every build.

1. **App IDs** (developer.apple.com › Certificates, IDs & Profiles › Identifiers):
   * `io.github.gmoyle.livebackdrop`, with the **System Extension** capability.
   * `io.github.gmoyle.livebackdrop.camera`, for the extension. The extension
     uses an app group named after your Team ID
     (`TEAMID.io.github.gmoyle.livebackdrop`), which needs no registration.
2. **Certificate:** a **Developer ID Application** certificate. Export it from
   Keychain Access as a `.p12` with a password.
3. **Profiles:** a **Developer ID** provisioning profile for each App ID.
4. **Notary key:** App Store Connect › Users and Access › Integrations › App
   Store Connect API: create a key (Developer access) and download the `.p8`.
   Note its Key ID and the Issuer ID.
5. **Repository secrets** (GitHub › Settings › Secrets and variables › Actions).
   For files, paste the output of `base64 -i <file> | pbcopy`:

   | Secret | Value |
   |---|---|
   | `APPLE_TEAM_ID` | Your 10-character Team ID |
   | `MAC_CERT_P12` | base64 of the `.p12` |
   | `MAC_CERT_PASSWORD` | its password |
   | `MAC_APP_PROFILE` | base64 of the app's `.provisionprofile` |
   | `MAC_EXT_PROFILE` | base64 of the extension's `.provisionprofile` |
   | `NOTARY_KEY` | base64 of the `.p8` |
   | `NOTARY_KEY_ID` | the key's ID |
   | `NOTARY_ISSUER` | the Issuer ID |

`scripts/set-mac-secrets.sh` checks the files in `~/LiveBackdropSigning` and
sets all eight secrets for you. Run it yourself in Terminal (`DRY_RUN=1` checks
without sending anything).

The current Developer ID certificate expires on **1 February 2027**. Before
then, make a new one, make both profiles again with it, and rerun the script.
Apps already notarised keep working after it expires.

To sign locally, set the same values as environment variables, using file
paths instead of base64 (see the top of `scripts/build-mac.sh`).

Status
------

Releases are signed and notarised. CI builds every change, tests the windows and
the Swift layer (Vision, cameras, hotkeys) on GitHub's Macs, and checks the app
starts. It can't install the camera extension, because macOS asks a person to
allow it, so that part isn't tested automatically.

**Known problem:** in a test on one of GitHub's virtual Macs, the downloadable
model's cut-out through Core ML was partly wrong. If yours looks wrong, choose the one built
into macOS in Settings › Camera, which is the default.

Please report anything odd with
Settings › General › "Copy Diagnostics", or "Request Help…" to email it.
