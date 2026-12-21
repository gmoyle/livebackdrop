LiveBackdrop architecture
=========================

Projects
--------

| Project | Target | Contents |
|---|---|---|
| `src/LiveBackdrop.Core` | `net8.0` (any OS) | Imaging, sources, segmentation, discovery, pipeline, settings. No Win32. |
| `src/LiveBackdrop.App` | `net8.0-windows` | WinForms tray app, OBS virtual-camera sink, DPAPI, hotkeys, start-at-login. |
| `tests/LiveBackdrop.Core.Tests` | `net8.0` | xUnit tests for Core, including optional real-ffmpeg and real-model tests. |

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
     the fallback image (or a built-in gradient);
   * blurs and colour-corrects it, cached by (frame sequence, settings), so a
     static fallback is prepared once; blur runs at quarter resolution and is
     upsampled;
   * alpha-blends the latest foreground pair over it;
   * writes the result to every `IFrameSink` and raises `FrameReady` for the
     preview.

Because the mask always belongs to the frame it is applied to, a slow model
lowers how often *you* update, never the output frame rate, and never leaves
ghost edges. The live background keeps moving at full rate either way.

Camera switches and effect changes are safe from any thread and take effect on
the next frame. A segmenter that fails to load degrades to pass-through
instead of stopping the pipeline.

Output
------

`ObsVirtualCameraSink` (App) writes NV12 frames into the `OBSVirtualCamVideo`
shared-memory queue that the OBS Virtual Camera DirectShow filter reads: an
80-byte header (aligned to 96), then three 32-byte-aligned slots, each holding
a 32-byte frame header (timestamp) plus NV12 data. The layout and its
arithmetic live in `Core/Output/ObsQueueLayout` and are unit tested.

Discovery (`Core/Discovery`)
----------------------------

* **ONVIF**: WS-Discovery probe for `NetworkVideoTransmitter`, sent from every
  IPv4 interface. Selecting a result runs `GetCapabilities` →
  `GetProfiles` → `GetStreamUri` with a WS-Security UsernameToken digest.
* **Wyze**: reads `/api` from docker-wyze-bridge. It accepts both object and
  array response shapes and builds `rtsp://<bridge>:8554/<name_uri>` when no
  URL is given.

Settings
--------

`%AppData%\LiveBackdrop\settings.json` holds the settings, written atomically.
A corrupt file is kept as `settings.json.broken-<timestamp>` and defaults are
used. Logs go to `%LocalAppData%\LiveBackdrop\logs`, and the model to
`%LocalAppData%\LiveBackdrop\models`.
