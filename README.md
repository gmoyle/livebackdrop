LiveBackdrop
============

**Put yourself in front of a live camera feed on any video call.**

LiveBackdrop is a Windows tray app that takes your webcam, cuts you out with
on-device AI, and places you in front of a *live* background — your Wyze garden
camera, any RTSP/IP camera, or a looping video — then presents the result as a
webcam that Zoom, Teams, Google Meet, Slack, Discord and others can select.

No OBS scenes to set up, no cloud processing: every frame stays on your PC.

```
 Foreground camera   Built-in webcam            ▾
 Live background     Wyze – Garden camera       ▾
 Background blur     ███░░░░░░░░░  15%
 Background removal  ☑ Enabled
 Automatic recovery  ☑ Enabled
                     [ Start Virtual Camera ]
```

* Platform: Windows 10 (2004+) / Windows 11, x64
* Language: C# / .NET 8, WinForms
* Status: **0.1 — first working build.** The engine is covered by tests and
  runs end-to-end; the Windows UI and virtual-camera output have been
  compiled but not yet tried on a Windows machine.

Features
--------

| | |
|---|---|
| **Live backgrounds** | Any RTSP or HTTP camera, Wyze cameras (via docker-wyze-bridge), a webcam, or a video/image file. |
| **Camera discovery** | "Find cameras…" scans for ONVIF IP cameras and asks your Wyze bridge for its camera list; ONVIF stream addresses are resolved for you after signing in. |
| **AI background removal** | Robust Video Matting, run locally with ONNX Runtime on any DirectX 12 GPU (NVIDIA, AMD, Intel) or the CPU. It's a *video* matting model, so hair and edges stay stable between frames. |
| **Look controls** | Background blur, brightness, contrast, saturation and warmth; brightness/saturation for you; edge smoothing and softness; mirror. All apply live. |
| **Switch mid-meeting** | Tray menu or global hotkeys: **Ctrl+Alt+1…9** pick a background camera, **Ctrl+Alt+0** the fallback image, **Ctrl+Alt+R** toggles removal. |
| **Automatic recovery** | Dropped or frozen streams are detected (stall watchdog) and reconnected with exponential backoff, independently for your camera and the background. |
| **Static fallback** | While the live background is down, your chosen image (or a neutral gradient) is shown instead, and you're notified when it drops and comes back. |
| **Tray app** | Runs in the system tray; can start with Windows, start minimised and start the virtual camera on launch. |
| **Private** | No cloud video processing. Camera passwords are encrypted with Windows DPAPI. |

Getting started
---------------

1. **Install OBS Studio once** (free, [obsproject.com](https://obsproject.com)).
   LiveBackdrop uses the *OBS Virtual Camera* driver that it installs. You
   don't need to open or configure OBS — just don't turn on OBS's own
   "Start Virtual Camera" at the same time.
2. **Get ffmpeg**: put `ffmpeg.exe` next to `LiveBackdrop.exe` (or on your
   PATH). Any recent build works, e.g. the "essentials" build from
   [gyan.dev](https://www.gyan.dev/ffmpeg/builds/).
3. **Run LiveBackdrop.** The first time you use background removal it offers
   a one-time 15 MB model download (checked against a pinned SHA-256).
4. **Add cameras**: *Cameras…* to add your webcam and streams by hand, or
   *Find cameras…* to scan the network.
5. Pick your **foreground camera** and **live background**, then
   **Start Virtual Camera**. In your meeting app, choose **"OBS Virtual Camera"**
   as the camera.

### Wyze cameras

Wyze cameras don't offer ONVIF, and Wyze's RTSP firmware is discontinued for
most models. The dependable route is
[docker-wyze-bridge](https://github.com/mrlt8/docker-wyze-bridge), which signs
in to your Wyze account and republishes each camera as a local RTSP stream
(`rtsp://<bridge>:8554/<camera-name>`). Point LiveBackdrop at the bridge's web
address under *Options → Wyze cameras* and *Find cameras…* lists every camera
it serves. If you do run the RTSP firmware, add the camera by its URL
(`rtsp://user:pass@<camera-ip>/live`).

Building
--------

```powershell
dotnet build LiveBackdrop.sln -c Release
dotnet test  LiveBackdrop.sln
dotnet publish src/LiveBackdrop.App -c Release -r win-x64 --self-contained -o dist/LiveBackdrop
```

The `build` GitHub Actions workflow does the same on `windows-latest` and
uploads the published app as an artifact on every push.

`LiveBackdrop.Core` targets plain `net8.0`, so the engine builds and its tests
run on Linux and macOS too. Integration tests use the real `ffmpeg` if it's
on PATH and the real model if `LIVEBACKDROP_MODEL` points at it; otherwise they
pass trivially.

How it works
------------

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md). In short:

```
webcam ─ffmpeg─► ResilientFrameSource ─► segmentation thread ─(frame+mask)─┐
                                                                            ├─► render thread ─► OBS Virtual Camera
garden cam ─ffmpeg─► ResilientFrameSource ─► blur / colour ─────────────────┘        (30 fps)    └─► preview
                         └─ offline? ─► fallback image
```

Known limitations
-----------------

* **Needs the OBS Virtual Camera driver.** A native Windows 11 virtual camera
  (`MFCreateVirtualCamera`) that removes this dependency is the obvious next
  step; outputs are pluggable (`IFrameSink`).
* Apps see the camera as "OBS Virtual Camera", not "LiveBackdrop".
* Not yet tested on real Windows hardware, so expect rough edges in the UI.
* No installer yet; run it from the published folder.

Licensing note
--------------

The background-removal model, [Robust Video Matting](https://github.com/PeterL1n/RobustVideoMatting),
is GPL-3.0. LiveBackdrop downloads it at first use rather than bundling it.
FFmpeg and OBS are separate programs that the user installs. Choose a licence
for this repository with that in mind; GPL-3.0 is the simplest compatible choice.
