LiveBackdrop
============

**Put yourself in front of a live camera feed on any video call.**

LiveBackdrop is a Windows and Mac app that takes your webcam, cuts you out with
on-device AI, and places you in front of a *live* background — a Wyze
camera, any RTSP/IP camera, or a looping video — then presents the result as a
webcam — **"LiveBackdrop Camera"** — that Zoom, Teams, Google Meet, Slack,
Discord and others can select.

One download, nothing else to install: no OBS, no Docker, no Wyze bridge, and
no cloud processing. Every frame stays on your computer.

![LiveBackdrop's main window: cameras and backgrounds on the left, the live preview in the middle, and the Look settings on the right](docs/images/main-window.png)

*The Windows app. The person is AI-generated and the lake is a drawing, standing in for a webcam and a live camera.*

* Platforms: Windows 10 (2004+) / Windows 11, x64; **macOS 13+ on Apple Silicon** (see [docs/MAC.md](docs/MAC.md))
* Language: C# / .NET 8 (WinForms on Windows, Avalonia on the Mac, with a thin Swift layer)
* Status: see [Releases](https://github.com/gmoyle/livebackdrop/releases/latest) for the
  current version. Every build is tested on Windows and macOS before it's
  released, including the virtual camera, the installer and the windows' layout.

Features
--------

| | |
|---|---|
| **Backgrounds** | A camera on your network (ONVIF), a Wyze camera, any RTSP or HTTP stream, a camera on this computer, or a video or picture. |
| **Finds the stream for you** | Give it the address of a camera's web page, such as `http://192.168.1.50`, and it looks for the video there. No need to know the port or path. It asks for a password only if the camera does. Many public webcam pages work too: it follows the page's player to its video. A page with several cameras, such as a ski resort's, lists them by name to choose from. |
| **Empty-room pictures** | A countdown gives you time to step out of view, then LiveBackdrop photographs the empty room. Like a green screen, it then knows exactly what to remove: it cleans up what the AI gets wrong and copes with your shadow and the camera's auto-exposure. Keep several (morning, evening, lamp on…): the best match is picked automatically, and LiveBackdrop suggests a new one when the room looks different at a new time of day. It never asks while a meeting app is using the camera. |
| **Automatic cut-out method** | Uses the empty room alone when it agrees closely with the AI (much faster, with the AI spot-checking every couple of seconds), both together when they disagree, and the AI alone when no picture matches the room any more. |
| **Every Windows camera** | Webcams and capture cards, plus cameras that only Windows' newer camera system offers, such as network cameras added in Windows Settings → Cameras. Those are captured directly through Windows' camera API. |
| **Wyze, built in** | Sign in once and pick cameras. Video streams directly from the camera over your home network through a built-in relay (go2rtc) — no bridge, no Docker. |
| **Camera search** | No need to know what kind of camera you have: LiveBackdrop offers to look on this computer and your home network (ONVIF cameras, ones with video on a web page, and ones that answer on the usual camera ports) and lists what it finds. |
| **Own virtual camera** | "LiveBackdrop Camera", a native DirectShow driver in 64- and 32-bit builds. Installing it is one Windows administrator prompt, from inside the app. |
| **AI background removal** | Robust Video Matting, run locally with ONNX Runtime on any DirectX 12 GPU (NVIDIA, AMD, Intel) or the CPU. It's a *video* matting model, so hair and edges stay stable between frames. |
| **Look controls** | Background blur, brightness, contrast, saturation and warmth; brightness/saturation for you; edge smoothing and softness; mirror. All apply live. |
| **Switch mid-meeting** | Tray menu or global hotkeys: **Ctrl+Alt+1…9** pick a background, **Ctrl+Alt+0** the backup, **Ctrl+Alt+R** turns the cut-out on or off, **Ctrl+Alt+H** is "hide me", **Ctrl+Alt+B** is "be right back". |
| **Automatic recovery** | Dropped or frozen streams are detected (stall watchdog) and reconnected with exponential backoff, independently for your camera and the background. |
| **Backup** | While a background is down, the backup (a picture or video you choose, or a neutral gradient) is shown instead, and you're notified when it drops and comes back. |
| **Light on your PC** | The AI looks only at the area around you, at a size that keeps the detail on you, and skips frames where nothing moved. Sitting at a desk, that's typically half the work or less. Blur, colour and blending run on the GPU, and the AI can use the NPU on Copilot+ PCs (Settings). |
| **Lit like you're there** | Your brightness and colour follow the scene behind you a little (warmer in front of a sunset, dimmer at dusk), eased in so passing clouds don't flicker. |
| **Window depth** | The scene shifts a little when you move your head, so it reads as a real view behind you rather than a flat picture. |
| **Always daylight** | When your background camera switches to night vision, LiveBackdrop plays a daytime recording of it instead, looped seamlessly. It records one the first time the camera shows good daylight, re-records when the light is clearly better, and refreshes weekly. It works from how the picture looks, not the clock, so any camera and time zone works. It switches back to live in the morning. |
| **Privacy guard** | Someone walking past behind you, or brushing past you, is kept out of the picture. Someone who sits down next to you on purpose appears after a few seconds. |
| **Be right back** | **Ctrl+Alt+B** (or the tray menu) hides you behind a "Be right back" card over the live background, with your own message if you like, or freezes the picture instead (Look). Press it again when you're back. |
| **Hide me** | **Ctrl+Alt+H** (or Hide me in the command bar or the tray menu) takes you out of the picture, so the meeting sees only the live background, with nothing over it. For when the view matters more than you. Press it again to come back. |
| **Camera on demand** | The virtual camera waits on standby and starts working the moment Zoom, Teams or a browser opens it, then idles again a few seconds after they let go. No button to remember, and no CPU, GPU or network used while nobody is watching. |
| **Tray app** | Runs in the system tray; can start with Windows and start minimised. |
| **Updates itself** | Once a day it asks GitHub for the latest release. When there's a new one it offers it once (never mid-meeting); on Windows it then downloads it, checks its SHA-256 and restarts, keeping your settings. On a Mac you [replace the app yourself](docs/MAC.md#installing). Turn the check off in Settings. |
| **Says why a camera is missing** | If Windows has no camera to offer, LiveBackdrop says what it found: blocked in Windows' privacy settings, switched off, a missing driver, or no camera at all. |
| **Request help** | Settings › General → "Request help" shows a report (the PC, its cameras, versions, status, settings, recent log) and opens an email to paste it into. Passwords, keys, sign-in names and stream credentials are removed, and nothing is sent until you press Send. "Copy diagnostics" gives you the same report for a GitHub issue. |
| **Private** | No cloud video processing. Camera passwords are encrypted with Windows DPAPI. The only request LiveBackdrop makes on its own is the daily update check: an anonymous request to GitHub. |

Getting started
---------------

On a Mac, see [docs/MAC.md](docs/MAC.md). On Windows:

1. Download the latest `…-win-x64-setup.exe` from [Releases](https://github.com/gmoyle/livebackdrop/releases/latest) and run it.
   It installs for you only and needs no administrator. To run LiveBackdrop
   without installing it, unzip the `…-win-x64.zip` instead and run `LiveBackdrop.exe`.
   The first time, a short setup walks you through the steps below and ends
   with a preview of how you'll look in a meeting. You can run it again from
   **Settings › General**.

   ![The first page of the setup: adding LiveBackdrop Camera and the AI model, with a pretend meeting on the right](docs/images/setup.png)

   To do it by hand instead:
2. Click **Turn camera on**. The first time, LiveBackdrop offers to add
   **LiveBackdrop Camera** to Windows; approve the administrator prompt once.
3. The first time you use the cut-out it offers a one-time 15 MB model
   download (checked against a pinned SHA-256).
4. Choose the **main camera**, the one pointed at you, under **Main camera**
   at the left. Then click **+** next to **Backgrounds** and let it search
   for cameras, or choose it yourself: a Wyze camera, a webcam page or stream
   address, a video or picture, or another camera on this PC.

   ![Adding a camera: LiveBackdrop offers to search for it, or you choose it yourself](docs/images/add-camera.png)
5. Click the background to use. In your meeting
   app, choose **LiveBackdrop Camera**. From then on LiveBackdrop starts by
   itself whenever an app opens the camera (turn this off under **Settings**
   to keep it running all the time).

Windows may say the installer is from an unknown publisher, because it isn't
code-signed. Each release lists the installer's SHA-256 so you can check it.

**Moving from the zip:** run the installer, then open **Settings › General**
and click **Repair** under LiveBackdrop Camera, so Windows uses the installed
copy. After that you can delete the unzipped folder. Your settings are kept.

**Removing it:** uninstall LiveBackdrop from Windows' Installed apps (Apps &
features on Windows 10). That removes the app and LiveBackdrop Camera, and
keeps your settings and recordings in `%AppData%\LiveBackdrop` and
`%LocalAppData%\LiveBackdrop`.

### Cameras with a web page

<img src="docs/images/stream-address.png" width="383" align="right" alt="Adding a background by its address, with only the camera's web page address filled in">

Many cameras, including ESP32 ones, show their picture on a small web page.
Click **+** next to **Backgrounds** and search, or choose it yourself: pick
**A stream address** and enter what
you'd type in the browser. **Add** connects to it right away, and asks for a
user name and password only if the camera wants them.

It looks at what the page itself shows, then at the places cameras usually put
their video, and only ever asks that camera. If it finds nothing, enter the
stream's own address, which the camera's settings or manual should give.

For a camera to try it with, see
[xiao-sense-cam](https://github.com/gmoyle/xiao-sense-cam), firmware for the
Seeed Studio XIAO ESP32-S3 Sense that serves several viewers at once.

<br clear="right">

### Wyze cameras

Click **+** next to **Backgrounds** (or **Main camera**), choose **A Wyze camera**, sign in with your Wyze email and password plus a free Wyze
**API key ID and API key** (from the
[Wyze developer console](https://developer-api-console.wyze.com/#/apikey/view)
— Wyze requires these for any third-party sign-in), and tick the cameras you
want.

Sign-in is used only to look up each camera's local address and key. The
video then streams directly from the camera on your network, through a private
copy of [go2rtc](https://github.com/AlexxIT/go2rtc) that LiveBackdrop runs on
`127.0.0.1` only. When the router hands a camera a new IP address, LiveBackdrop
picks it up from the account the next time it starts.

* Supported: Wyze cameras that use Wyze's TUTK protocol with current
  (DTLS) firmware — Cam v2, v3, v3 Pro, v4, Pan v1–v3, Outdoor, Floodlight,
  Video Doorbell v1/v2 and similar.
* Not yet: Wyze's newer **Gwell**-based models (Cam OG, OG Telephoto,
  Pan v4). LiveBackdrop lists them but marks them unsupported.
* Accounts with two-step verification can't sign in with an API key. Use a
  second Wyze account the cameras are shared with.

### If something doesn't work

<img src="docs/images/request-help.png" width="383" align="right" alt="Request help: a box for what's going wrong, and the report that goes with it">

Open **Settings › General** and click **Request help**. Say what's going wrong,
look over the report, and **Open email** starts a message to paste it into.
Nothing is sent until you press Send.

<br clear="right">

### Already have OBS?

If OBS Studio's virtual camera is installed and you haven't installed
LiveBackdrop Camera, LiveBackdrop feeds OBS's camera instead. Both drivers use
the same frame-queue format.

Building
--------

```powershell
./scripts/fetch-redist.ps1          # builds the camera driver, downloads go2rtc + ffmpeg (hash-checked)
dotnet build LiveBackdrop.sln -c Release
dotnet test  LiveBackdrop.sln
dotnet publish src/LiveBackdrop.App -c Release -r win-x64 --self-contained -o dist/LiveBackdrop
iscc "/DSourceDir=$PWD\dist\LiveBackdrop" "/O$PWD\dist" installer\LiveBackdrop.iss   # the installer; needs Inno Setup 6
```

The `build` GitHub Actions workflow does the same on `windows-latest`. It
also registers the camera driver, captures frames back from it through
DirectShow as a meeting app would, and relays a stream through go2rtc. Then it
uploads the complete app folder as an artifact on every push.

For the Mac app, see [docs/MAC.md](docs/MAC.md#building). The workflow builds
it on a `macos-15` runner, tests it there, and checks that it starts.

`LiveBackdrop.Core` targets plain `net8.0`, so the engine builds and its tests
run on Linux and macOS too. Integration tests use the real `ffmpeg` if it's
on PATH and the real model if `LIVEBACKDROP_MODEL` points at it; otherwise they
pass trivially.

How it works
------------

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md). In short:

```
webcam ─ffmpeg─► ResilientFrameSource ─► segmentation thread ─(frame+mask)─┐
                                                                            ├─► render thread ─► shared memory ─► LiveBackdrop Camera
Wyze cam ─go2rtc─ffmpeg─► ResilientFrameSource ─► blur / colour ────────────┘        (30 fps)    └─► preview      (DirectShow DLL in Zoom/Teams/…)
                         └─ offline? ─► the backup
```

Making a release
----------------

The `release` workflow (`.github/workflows/release.yml`) builds and tests both
apps with the version stamped in, then publishes one GitHub Release, for
example "LiveBackdrop v0.8.3", with all of these attached at once:

* `LiveBackdrop-v0.8.3-win-x64-setup.exe`, the installer
* `LiveBackdrop-v0.8.3-win-x64.zip`, also what the app's own updates download
* `LiveBackdrop-v0.8.3-osx-arm64.zip`, signed and notarised. Without the Apple
  secrets ([docs/MAC.md](docs/MAC.md#signing-and-notarisation-apple-developer-account)),
  it's attached as `…-osx-arm64-unsigned.zip`, marked as a test build. The
  apps' update check ignores it.
* a `.sha256` file for each.

If any build or test fails, nothing is published. A version that's already
released is refused. Versions with a suffix, such as `0.8.3-beta.1`, become
pre-releases.

* **From the website:** go to **Actions** → **release** → **Run workflow**,
  choose `main`, enter the version (e.g. `0.8.3`) and click **Run workflow**.
  The `v0.8.3` tag is created on the commit that was built.
* **From git:** `git tag v0.8.3 && git push origin v0.8.3`.

Known limitations
-----------------

* LiveBackdrop Camera is a DirectShow camera. Desktop meeting apps and
  browsers see it. Apps that only use Windows 11's newer camera stack, such
  as the built-in Camera app, don't. A Windows 11 Media Foundation virtual
  camera is the natural follow-up.
* Gwell-based Wyze models aren't supported yet (see above).

Licensing note
--------------

See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). The bundled FFmpeg
build and the background-removal model (downloaded at first use) are GPL-3.0,
so GPL-3.0 is the simplest licence for this repository.
