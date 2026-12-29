LiveBackdrop architecture
=========================

Projects
--------

| Project | Target | Contents |
|---|---|---|
| `src/LiveBackdrop.Core` | `net8.0` (any OS) | Imaging, sources, segmentation, discovery, pipeline, settings. No Win32. |
| `src/LiveBackdrop.Host` | `net8.0` (any OS) | `AppController`: the app's state and actions, shared by both apps. It reaches the OS only through `IAppPlatform` (secrets, the virtual camera, cameras, person finder, GPU effects, the away card). |
| `src/LiveBackdrop.App` | `net8.0-windows` | WinForms tray app and `WindowsPlatform`: camera-driver install, DPAPI, hotkeys, start-at-login. |
| `src/LiveBackdrop.Mac` | `net8.0` (runs on macOS) | Avalonia menu bar app and `MacPlatform`, over the Swift layer through `Native/MacNative.cs`. |
| `native/LiveBackdropCam` | C++ (CMake) | DirectShow virtual camera DLL, x64 + x86. |
| `native/mac` | Swift | `Bridge`: `libLiveBackdropMac.dylib` (AVFoundation cameras, Vision, the camera sink, Keychain, hotkeys, login item, notifications) with a plain C interface. `CameraExtension`: the CoreMediaIO camera extension. `Bundle`: Info.plists and entitlements. |
| `tests/LiveBackdrop.Core.Tests` | `net8.0` | xUnit tests for Core, including optional real-ffmpeg and real-model tests. |
| `tests/LiveBackdrop.Mac.Tests` | `net8.0` | The Mac windows on Avalonia's headless platform (any OS), and the Swift layer on a Mac. |

The Mac design, and why it was chosen over a Swift rewrite, .NET's macOS
bindings, NativeAOT or Electron, is in [MAC.md](MAC.md#how-its-built).

Pixel format
------------

Everything inside the pipeline is tightly packed **BGRA, 8 bits per channel**,
at the output resolution (default 1280×720). FFmpeg scales every source to
*cover* that size and centre-crops it, so the compositor never resizes. Frames
are reusable buffers, so the steady state allocates nothing large.

Sources (`Core/Sources`)
------------------------

* **`FfmpegFrameSource`** runs `ffmpeg` as a child process and reads raw BGRA
  frames from its stdout. One decoder handles webcams (DirectShow), RTSP,
  HTTP/MJPEG/HLS and files. Because it runs out of process, a bad stream can't
  crash the app, and killing the process is always a clean way to give up.
  RTSP uses TCP, `nobuffer` and `low_delay` for low latency.
* **`StreamFinder`** turns the address of a camera's web page into its video's.
  `FfmpegFrameSource` asks it only after ffmpeg has said a web address isn't
  video: it reads the page, tries what the page mentions and then some usual
  places, and takes the first that answers with a video content type. It never
  asks another host for a camera at home or one with a sign-in. For a public page it
  also follows frames and same-site scripts, six files at most, to an HLS
  playlist on any public host. The saved address stays as typed.
 * **`NetworkCameraScan`** runs only when the user asks to search. It looks at the
  254 addresses around this computer's, on private networks only, for cameras that
  ONVIF doesn't find: video behind a web page, or an open RTSP port.
 * **`StreamSetup`** is what the add screen runs. The screen asks only for an
  address; this connects, tries the other RTSP transport if the first may be the
  problem, and reports whether the camera works, wants a sign-in, or can't be
  reached. The sign-in fields appear only when it wants one.
* **`ResilientFrameSource`** wraps a source factory and keeps it alive:
  * a watchdog cancels an attempt when no frame arrives for `StallTimeout`
    (twice that while connecting), which catches the common "socket open,
    no video" failure;
  * reconnects with exponential backoff (1 s, 2 s, 4 s … 30 s), reset after
    a good frame;
  * holds the latest frame, which the render loop copies under a lock.
  With automatic recovery off it stops at `Failed` after the first failure.

Segmentation (`Core/Segmentation`)
----------------------------------

`RvmSegmenter` runs Robust Video Matting (MobileNetV3, fp32 ONNX) with
ONNX Runtime: DirectML on Windows when available, otherwise CPU. The network
input is the frame resized to `SegmentationWidth` (256–768 px wide).
`downsample_ratio` is chosen so the internal resolution is about 512 px. RVM is
recurrent, so the four hidden-state tensors are fed back every frame and reset
when the camera changes. The alpha output is upsampled to frame size, then
`MaskRefiner` applies temporal smoothing and a small feather.

The model is fetched on first use from the RVM GitHub release and verified
against a pinned SHA-256 (`ModelStore`).

Pipeline (`Core/Pipeline/BackdropPipeline`)
-------------------------------------------

Two threads:

1. **Segmentation thread.** For each new camera frame: mirror, find the
   person, refine the mask, colour-correct, then publish **(frame, mask)** as
   a matched pair. It runs as fast as the model allows.
2. **Render thread.** Runs at a fixed output rate (default 30 fps). Each tick
   it:
   * picks the background: the live camera if it has a fresh frame, otherwise
     the backup background (or a built-in gradient);
   * blurs and colour-corrects it, cached by (frame sequence, settings), so a
     static fallback is prepared once; blur runs at quarter resolution and is
     upsampled;
   * alpha-blends the latest foreground pair over it;
   * writes the result to every `IFrameSink` and raises `FrameReady` for the
     preview.

**GPU effects** (`GpuCompositor`, on with "Use the GPU"). The render
thread's work also runs as Direct3D 11 compute shaders: the background's
quarter-resolution box blur, colour tables and saturation, and blending.
They're compiled at start-up by Windows' own `d3dcompiler_47`. Pixels are
packed BGRA in structured buffers, and the integer maths and rounding match
`Compositor`, so the result is the same to within one level (CI checks this
on the WARP software device). The prepared background stays on the GPU, so
a new foreground costs one upload of you and the mask and one download of
the finished frame. Machines with only the "Basic Render" driver stay on the
CPU. Any GPU error switches to the CPU for the rest of the run.

When the only thing listening is the virtual camera (no window showing a
preview, not "be right back"), the finished frame doesn't come back as BGRA
at all: a fifth shader converts it to NV12 (four pixels across per thread,
the same integer maths as `Nv12Converter`, checked byte for byte on CI) and
only that is read back, 1.5 bytes per pixel instead of 4, and copied into the
driver's shared memory. The app subscribes to `FrameReady` only while a
window is open, which is what lets this happen. If something needs the BGRA
frame later, `ReadResult` fetches the last blend. Without the GPU, the CPU
conversion runs two rows per task, straight into the shared-memory slot
(0.9 ms at 1280×720 on 4 cores, from 2.8 ms).

**Sharper edges** (`GuidedUpsampler`, in `RvmSegmenter`). The AI's cut-out
(512×288, or smaller on a crop) is scaled up to the camera's resolution with
a colour guided filter (He & Sun's fast guided filter) instead of bilinear
scaling. At low resolution each 5×5 neighbourhood fits alpha ≈ a·RGB + b
(a 3×3 solve per pixel, ε = 0.0015); a and b are smoothed, scaled up and
applied to the full-resolution colour, so the edge lands where the camera
picture has it. Where everything is one colour, a ≈ 0 and it's the plain
upscale. The fit runs at half the AI's size when that's at least 144 px on
the short side. On a synthetic head-and-shoulders scene, edge error drops
about 3× (36 → 12 levels at half size, 67 → 22 at a quarter), including when
you and the room are equally bright but differently coloured. Cost: about
4.5 ms per AI frame at 1280×720 on 4 CPU cores, on the AI thread.

**Relighting** (`Relighter`, "Match the background's light", default 50%).
Each new cut-out compares the average colour of you (mask ≥ 200) with the
visible background, sampled sparsely and ignoring clipped highlights and
deep shadows. It aims part of the way there: brightness by
(bg/you)^(0.35·s), limited to 0.75–1.3×; the colour cast per channel by
^(0.25·s), limited to 0.88–1.14×, and normalised so the cast doesn't change
brightness. Gains ease in at 12% per update. They're applied inside the
blend (lookup tables on the CPU, three multiplies in the shader), so they
cost nothing extra and touch only you.

**Window depth** (`Parallax`, default 30%). The head is the person's pixels
in a band below the top of the mask. A rest position follows it slowly
(about 20 s), and the background crop moves against the head's offset from
it (0.6× horizontally, 0.4× vertically, eased). The background is zoomed in
by up to 12% to leave room, so no edge ever shows. The crop is part of the
background cache key and changes only beyond 1/2000 of the frame, so a still
head doesn't cause a re-blur.

**Always daylight** (on by default). About once a second, `NightDetector`
samples the live background's brightness and colourfulness (max − min
channel). It counts as night when the picture is colourless (chroma < 5,
infrared night vision) or very dark (luma < 22), for 20 samples in a row,
and as day again after 20 day samples. While the background is live in good
daylight (luma > 70, chroma > 12), between 10:00 and 16:00, `AppController`
records a clip with `DaylightRecorder`: 40 s at 15 fps, piped as raw BGRA
into ffmpeg and encoded as H.264 to
`%LocalAppData%\LiveBackdrop\daylight\<camera>.mp4`. It does this when there's
no recording or it's over a week old, at most one attempt an hour. The file
appears only when complete. At night the pipeline plays the recording
through a looping file source in place of the live picture. The live camera
keeps running underneath, so day is noticed and the switch back is
automatic.

Because the mask always belongs to the frame it is applied to, a slow model
lowers how often *you* update, never the output frame rate, and never leaves
ghost edges. The live background keeps moving at full rate either way.

**Focusing the AI** (`FocusedSegmenter`, on by default). `FocusTracker`
finds the box around the person in the last mask, adds room to move (a
quarter of their width each side, a little headroom, down to the bottom of
the frame), and keeps the frame's aspect ratio. Only that crop goes to the
network, which runs at a proportionally smaller size (`IScalableSegmenter`,
in 1/8 steps and multiples of 16). The
detail on you stays the same and the work drops with the area. The box
changes only when needed, because each change resets RVM's recurrent state.
It goes back to the whole frame when:
* you reach the edge of the box;
* something changes outside it on a coarse 48×27 brightness grid (someone
  walking in). Cells that keep changing, like a TV or leaves, are ignored;
* nobody is found.
After a change it waits 15 runs before zooming in again.

**Built-in sizes** (Windows with a GPU, and Core ML on a Mac). The model takes any picture size,
which makes DirectML go back and forth with the CPU on every frame.
`FixedSizeModel` writes the sizes and `downsample_ratio` into the model as
it's loaded, so a frame is one piece of GPU work with the same result. Each
size needs a session of its own, and keeping them all would take over 1 GB, so
there is one at a time: the next is prepared in the background while the
network carries on at the present size, and a smaller one only after it has
been wanted for 2 seconds. If a PC can't run it, `RvmSegmenter` uses the model
as it was made. On a Mac it uses the CPU instead, because Core ML gives a wrong
cut-out with flexible sizes; `AcceleratedCutoutTests` compares it with the CPU's.
Core ML takes seconds to prepare a size, so `PreparedModels` keeps the result in
`models/coreml` (about 30 MB for each of up to 8 sizes) for the next start.
On Windows, with a 30 fps clip and the box on a person at a desk, updates
went from about 10 to 30 a second.

Measured on a 4-core CPU with the real model: 106 ms per run for the whole
frame (512×288), 58 ms for a person at a desk (384×224), and 27 ms for a
smaller person (256×144).

**NPU** (off by default: "Use the NPU" in Settings). On Copilot+ PCs, Windows
ML installs the chip vendor's ONNX Runtime execution provider (Qualcomm QNN,
Intel OpenVINO, AMD Vitis AI) as a system package. `NpuProviders` finds
packages whose name contains "WinML" and registers their
`onnxruntime_providers_*.dll` with our ONNX Runtime
(`RegisterExecutionProviderLibrary`, ORT 1.22+). `RvmSegmenter` then looks
for an `OrtEpDevice` whose hardware type is NPU. It runs the model twice
(the second run with the real recurrent-state shapes) before relying on
it, because NPUs support fewer operations. If anything fails, it falls back
to DirectML and then the CPU. Nothing is downloaded.

**Hiding people behind you** (`SubjectGuard`, on by default; runs on the
final cut-out before edge refinement). The mask is reduced to a 96-column
grid of on/off cells and split into connected shapes. "You" is the shape
that best overlaps last frame's you, or the largest at the start, so a
bigger shape walking close past the camera doesn't take over. Kept: you,
shapes within about 4% of the width of you (a hand or a mug), and shapes at
least 35% of your size whose cells have been occupied for 4 s on average
(someone sitting down to join you). Everything else is cleared, plus a
one-cell margin for soft edges.

Someone touching or overlapping you is one shape with you, so the guard
also keeps a slowly updated "home" map of where your cells usually are
(1.5 s time constant). When your shape suddenly grows by more than 15%
while you still hold at least 85% of your home, the new cells far from home
are taken as a newcomer: the largest connected piece of them, if it's at
least 20% of your usual size, is cleared. It counts towards the same 4 s
stay as a separate shape, so someone who leans in to join you appears.
Leaning or moving keeps you whole because you leave your home as you go;
a raised arm is too small to count. A newcomer who arrives before the guard
has learned you (the first 1.5 s), or who covers most of you, isn't separated.

**Be right back** (`BackdropPipeline.SetAway`). The render thread checks
the mode last, just before the frame goes to the sinks. *Card* skips the
blend, copies the prepared background (so parallax and the live view keep
moving) and draws the card over it: a frame-sized BGRA image with straight
alpha, drawn by the app with System.Drawing (`AwayCard`). *Frozen* saves the
last output frame on entry and repeats it. Leaving either mode forces one
fresh blend. The app re-applies the mode when the pipeline is rebuilt.

**Skipping still frames** (`StillnessGate`, on by default, wrapped around the
focused segmenter). Before each run it builds a 64×36 brightness grid, each
cell the average of a 4×4 block to flatten camera noise. It compares the grid
with the frame the AI last saw, not the previous frame, so slow drift adds
up. If fewer than 0.4% of cells moved by more than 10 levels, the last mask
is reused. The AI still runs at least once a second.

Camera switches and effect changes are safe from any thread and take effect on
the next frame. A segmenter that fails to load degrades to pass-through
instead of stopping the pipeline.

Empty-room pictures (clean plates)
----------------------------------

`CleanPlateBuilder` averages about 1.5 s of the empty room into a `CleanPlate`.
For each pixel it keeps the mean colour and how much its brightness
flickered. A camera can have up to 8 plates, each with a name and capture
time. They're stored under `%LocalAppData%\LiveBackdrop\plates\<camera>\`,
in camera orientation (not mirrored).

**Choosing a plate.** `PlateMatcher.Score` checks every plate against the
live frame about once a second. It uses a sparse grid, skips the area around
the last cut-out, and corrects for exposure. The best plate is used; the
current one is kept unless another is clearly better, to avoid flip-flopping.
The best score is published as `PipelineStatus.RoomMismatch`.

**Keying** (`PlateKeyer`) happens in two steps.

1. **Difference.** It compares the frame with the plate and gets 0 where the
   room is unchanged, 255 where something differs:
   * Per-channel gains, measured on last frame's background, absorb
     auto-exposure and white-balance drift.
   * Colour is compared relative to brightness, and darkening counts a third,
     so shadows stay background.
   * The threshold widens where the pixel flickered during capture.
2. **Fusion with the AI mask.** Quarter-resolution wide blurs give "near the
   person", "deep inside" and "lots changed nearby". The keyer then:
   * removes AI alpha where the room is unchanged;
   * adds the difference near the person;
   * lets the AI win deep inside the outline where plenty changed around it.

**Choosing the method** (`CutoutController`, pure logic with an injected
clock). In *Automatic*:

* If no plate matches (mismatch above 15% for 2 s), it uses the AI only,
  until a plate matches again (below 8% for 2 s).
* Otherwise it uses AI + empty room. It measures agreement (IoU) between the
  AI and the difference, and once that averages 94% or more over 12 frames,
  it switches to the empty room only.
* In empty-room-only mode, the AI spot-checks with a 3-frame burst every 2 s.
  It's reset first, because its recurrent state is stale. A check below 88%
  agreement, or the room drifting above 8% mismatch, brings the AI straight
  back.

The other modes force a method.

**Building the library** (`PlateLibrary`). Plates are tagged with the time of
day (morning, afternoon, evening, night). A capture is suggested in three
cases:

* there's no plate yet;
* nothing matches;
* the room is somewhat off (above 8%) at a time of day with no plate.

The condition must hold for a while first, and never while a meeting app is
using the virtual camera (see *Virtual camera*). With the window open the
suggestion is a banner; otherwise it's a tray notification that opens the
capture. "Not now" lasts until the time of day changes.

Virtual camera
--------------

Two halves that share a named memory-mapped queue:

* **Writer**: `Core/Output/SharedMemoryCameraSink` runs in the app. It holds an
  80-byte header (aligned to 96), then three 32-byte-aligned slots, each a
  32-byte frame header (timestamp) plus an NV12 frame. The layout lives in
  `FrameQueueLayout` and is unit tested. It's the same format OBS uses, so the
  app can feed OBS's driver if that's what's installed.
* **Driver**: `native/LiveBackdropCam`, about 900 lines of C++ with no
  DirectShow base-class dependency. It is a DirectShow source filter
  registered in the *Video Capture Sources* category as "LiveBackdrop
  Camera". Meeting apps load it in-process like any webcam. On each tick
  its streaming thread copies the newest frame from the queue and converts
  it to the negotiated format (NV12, YUY2 or I420, nearest-neighbour scaled
  if the app picked another size). If LiveBackdrop isn't publishing, it shows
  a dark placeholder instead. It handles the writer restarting or crashing.
  64- and 32-bit builds are produced. `regsvr32`, run elevated once from
  the app, registers them.

**Is a meeting app using it?** Each time the driver hands a frame to the
app hosting it, it writes a heartbeat into the queue header's reserved
bytes, at most every 250 ms: a `GetTickCount64` timestamp at offset 48 and
its process id at offset 56. OBS leaves those bytes zero. The app reads them
once a second (`SharedMemoryCameraSink.LastConsumer`). A heartbeat newer than
3 s means in use, and the process id gives a name ("in use by Zoom
Meetings").

**Camera on demand.** The driver writes the heartbeat whenever an app takes
a frame, including the placeholder, so the app can keep the queue open on
standby (state `Starting`, no frames) and still hear about a meeting app
opening the camera. `AppController` polls every 400 ms: when a heartbeat
appears it starts the pipeline, and the placeholder gives way to real frames
within about a second (the AI model stays loaded while idle, so only the
cameras need to reconnect). Eight seconds after the last heartbeat it stops
the cameras and processing and puts the queue back on standby
(`SharedMemoryCameraSink.Standby`). An open preview keeps it running. With
OBS's driver there's no heartbeat, so the camera simply runs all the time.

The app creates the mapping with an explicit security descriptor: full
access for the user and SYSTEM, read/write for app packages, and a
low-integrity label. That way consumers whose camera code runs with reduced
rights can still open it read-write. A consumer that only gets read access
still shows video; it just can't report.

Empty-room suggestions are never made while the camera is in use. With
OBS's driver, where use can't be detected, they're only made while the
window is in view.

CI registers the driver on a Windows runner, publishes a known colour, and
captures it back with `ffmpeg -f dshow`, the same path a meeting app takes.

Wyze
----

`Core/Wyze/WyzeCloudClient` signs in with the account's developer API key
and lists cameras. Each camera has a local IP, P2P id, key (`enr`), MAC,
model and DTLS flag; the client mirrors go2rtc's `pkg/wyze/cloud.go`. A saved
Wyze camera stores a `wyze://` source without its key, and the key is
DPAPI-encrypted separately.

To stream, `Go2RtcHost` runs the bundled go2rtc on 127.0.0.1, with random
free ports and other listeners off. The host registers the stream with its
API (`PUT /api/streams`) and ffmpeg reads the resulting local RTSP URL. The
registration happens on every (re)connect, so a restarted go2rtc recovers by
itself, and keys are never written to disk in go2rtc's config.

Discovery (`Core/Discovery`)
----------------------------

* **ONVIF**: WS-Discovery probe for `NetworkVideoTransmitter`, sent from every
  IPv4 interface. Selecting a result runs `GetCapabilities` →
  `GetProfiles` → `GetStreamUri` with a WS-Security UsernameToken digest.
* **Wyze**: the account's camera list (see *Wyze* above). Saved cameras'
  IP addresses are refreshed from it at startup.

Settings
--------

`%AppData%\LiveBackdrop\settings.json` holds the settings, written atomically.
A corrupt file is kept as `settings.json.broken-<timestamp>` and defaults are
used. Logs go to `%LocalAppData%\LiveBackdrop\logs`, and the model to
`%LocalAppData%\LiveBackdrop\models`.

**Updates** (`UpdateChecker`, `UpdateInstaller`, App `Updater`). Once a day
(and on "Check now") the app GETs `api.github.com/repos/gmoyle/livebackdrop/releases/latest`
with only a `LiveBackdrop/<version>` User-Agent. Pre-releases and drafts are
ignored, as are tags with a suffix. A newer version is offered once by a tray
balloon, deferred while an app is using the camera; it stays in the tray menu
and Options. Installing downloads `LiveBackdrop-vX-win-x64.zip` and its
`.sha256` (no checksum, or a mismatch, and nothing is installed), unpacks it
under `%LocalAppData%\LiveBackdrop\updates`, and starts the new
`LiveBackdrop.exe --apply-update <app folder> <pid>`, then exits. The new copy
waits for the old one to exit, copies itself over the app folder, renaming
aside (`*.lbold`) any file still in use, typically the camera driver loaded by
a meeting app, and starts the updated app with `--updated`, which opens its window. The next normal
start deletes the renamed files and the download. A folder the app can't
write to (e.g. Program Files) gets the release page instead.

**Windows installer** (`installer/LiveBackdrop.iss`, Inno Setup). It installs
for the current user into `%LocalAppData%\Programs\LiveBackdrop`, without
administrator rights, so the updates above keep working; after one, the app
corrects the version in Windows' Installed apps list. The app, not the
installer, registers the camera driver. Uninstalling unregisters it (one
administrator prompt) if it's the installed copy's, and keeps settings and
recordings. `scripts/test-installer.ps1` checks all of this in CI.

**Diagnostics** (`Redactor`, App `DiagnosticsReport`). The report collects
versions, the PC's model, its cameras as Device Manager, Windows and DirectShow
each list them, the camera privacy switches (`CameraCheck`), screen and DPI,
DXGI adapters, ONNX Runtime devices, driver and
camera state, the pipeline status, the settings and the last 400 log lines.
Before anything is shown, settings properties whose names mention passwords,
keys, tokens, secrets, e-mail or user names are emptied. Every string, log
lines included, has stream credentials (`user:pass@`), secret query values
(`enr`, `uid`, `password`, `token`…), e-mail addresses and the Windows user
name replaced.

**Frame pacing** (`PreciseSleeper`, `FrameTiming`). The render loop sleeps
on a high-resolution waitable timer (`CREATE_WAITABLE_TIMER_HIGH_RESOLUTION`,
Windows 10 1803+), which wakes within about a millisecond without raising the
system-wide timer resolution, then spins the last fraction of a millisecond.
`Thread.Sleep` would wake on the 15.6 ms system tick, turning 30 fps into a
31/47 ms rhythm (about 12 ms RMS jitter). The status reports the RMS and the
worst deviation of the gaps between frames over each second
(`FrameJitterMs`, `WorstFrameGapErrorMs`), and so does the diagnostics report.

**When the daylight loop is recorded** (`DaylightPlanner`, state in
`daylight\<camera>.json`). Each night check scores the live picture from 0
to 1: 0.6 × colourfulness (chroma, capped at 40) + 0.4 × exposure (best
around luma 150, falling off when dim or blown out), and 0 when it isn't
daylight (luma < 70 or chroma < 12). The best score seen fades with a
14-day half-life, so one glorious day doesn't set the bar for winter. It
records the first time the picture scores above 0, at any hour. After that
it re-records at most once every 20 hours, when the light is within 90% of
the best seen and 10% better than the saved clip. After 7 days it refreshes
the clip at any moment scoring 75% of the best. Recording is two ffmpeg
passes: the raw 40 s at CRF 18, then a re-encode where the last 2 s
cross-fade into the first 2 s (`xfade`), so the 38 s loop has no seam.

