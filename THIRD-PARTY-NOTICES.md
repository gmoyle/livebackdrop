Third-party components
======================

LiveBackdrop ships or downloads these programs. Each remains under its own
licence; links point to their source code.

| Component | Used for | How it's included | Licence |
|---|---|---|---|
| [go2rtc](https://github.com/AlexxIT/go2rtc) | Wyze P2P streaming relay | Bundled `go2rtc.exe` (Windows) / `go2rtc` (Mac), run as a separate process | MIT |
| [FFmpeg](https://ffmpeg.org) ([gyan.dev "essentials" build](https://www.gyan.dev/ffmpeg/builds/)) | Decoding cameras, streams and files | Bundled `ffmpeg.exe`, run as a separate process | GPL-3.0 (this build) |
| [Robust Video Matting](https://github.com/PeterL1n/RobustVideoMatting) | Background removal model | Downloaded on first use (SHA-256 pinned) | GPL-3.0 |
| [ONNX Runtime](https://github.com/microsoft/onnxruntime) + DirectML | Running the model on GPU/CPU | NuGet package | MIT |
| [FFmpeg](https://ffmpeg.org) ([Martin Riedl's macOS build](https://ffmpeg.martin-riedl.de)) | The same, in the Mac app | Bundled `ffmpeg` (arm64), run as a separate process | GPL-3.0 (this build) |
| [Avalonia](https://github.com/AvaloniaUI/Avalonia) | The Mac app's windows | NuGet package | MIT |
| [SkiaSharp](https://github.com/mono/SkiaSharp) | Drawing the Mac's "be right back" card and icons | NuGet package (with Avalonia) | MIT |
| [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) | Direct3D 11 bindings for GPU effects | NuGet package (managed DLLs) | MIT |

Wyze is a trademark of Wyze Labs, Inc. LiveBackdrop is not affiliated with or
endorsed by Wyze. OBS Studio is only used if you already have it installed.
