# OpenACam

Use an Android phone as a webcam and microphone on Windows 11, over USB or Wi-Fi.

I made this because I couldn't find another app that did what I needed to use my phone as a proper webcam for streaming and recording (no watermarks, no subscriptions, real camera controls, low CPU usage, and a native Windows virtual camera). Built with Claude and Gemini.

![OpenACam PC app](docs/images/pc-app.png)

It uses the Windows 11 virtual camera API (`MFCreateVirtualCamera`), so it shows up as **OpenACam (Windows Virtual Camera)** in OBS, Zoom, Teams, Discord, and browsers without needing a kernel driver.

## What it does

- **USB or Wi-Fi.** USB runs over `adb forward` with minimal latency and no network needed. Wi-Fi discovers the phone on the local network (mDNS), pairs once with a PIN, and encrypts the stream with TLS.
- **Video:** up to 1080p at 30 fps, or 720p at 60 fps on phones that expose high-speed Camera2 sessions. Supports MJPEG (good for USB) and hardware H.264 (better for Wi-Fi), with GPU decoding on Windows when available.
- **Camera controls from the PC:** exposure, ISO/shutter, white balance, focus, zoom, torch, anti-flicker, and stabilization, saved per device and lens.
- **Microphone:** streams 48 kHz PCM from the phone with optional noise suppression, routed through a virtual audio cable (such as [VB-CABLE](https://vb-audio.com/Cable/)).
- **Runs with the screen off:** the Android side runs in a foreground service, so you can lock the phone, black out the screen, or keep a local preview on.
- **Low overhead:** roughly 1.5% total CPU on an 8-core desktop at 1080p30 with preview open.
- **English and Spanish** UI, with system light/dark themes.

## Requirements

- **PC:** Windows 11 (x64)
- **Phone:** Android 10 or newer
- **USB:** USB debugging enabled in Android developer options
- **Microphone (optional):** [VB-CABLE](https://vb-audio.com/Cable/) or Voicemeeter (Windows requires a signed kernel driver for virtual microphones, so OpenACam outputs to a virtual cable instead)

## Install

Download the latest build from [Releases](../../releases):

1. Run `OpenACam-Setup-<version>.exe` on your PC. It installs the desktop app, registers the virtual camera, and can download `adb` from Google if you don't already have it.
2. Install the phone app either way:
   - **Over USB:** enable USB debugging on the phone, plug it in, and click **Connect** in OpenACam. If the app isn't installed on the phone yet, OpenACam will offer to push the bundled APK.
   - **Manually:** download `OpenACam.apk` from Releases (or grab `phone\OpenACam.apk` from the install folder) and install it on the phone.
3. Click **Connect**, then select **OpenACam (Windows Virtual Camera)** in whatever app you're using.

Keep the PC app open while using the camera — Windows only exposes the virtual camera while it's running. Some apps only enumerate cameras at startup, so restart them if it doesn't show up right away.

### Wi-Fi setup

1. Open the phone app settings and enable **Allow WiFi connections**.
2. Pick the phone (marked **Wi-Fi**) in the PC app and click **Connect**.
3. Enter the PIN shown on the phone the first time.

If the phone doesn't appear automatically (some devices drop mDNS while asleep), enter its local IP under **Phone IP address for WiFi**. All traffic stays on your LAN.

### Microphone setup

1. Install [VB-CABLE](https://vb-audio.com/Cable/). OpenACam detects it automatically within a few seconds.
2. Enable **Use the phone's microphone** in the **Audio** tab.
3. Select **CABLE Output** as your microphone in OBS, Discord, Zoom, etc.

## How it works

The Android app captures frames via Camera2, encodes them as MJPEG or H.264 (`MediaCodec`), and serves video, 48 kHz PCM audio, and control messages over a single TCP stream (see [docs/protocol.md](docs/protocol.md)).

On Windows, the desktop app decodes frames using WIC (MJPEG) or Media Foundation with DXVA GPU acceleration (H.264), renders the preview, and feeds a NativeAOT COM media source loaded by the Windows Frame Server. When no phone is connected, the virtual camera outputs a placeholder frame instead of failing.

### Performance

Measured with a Huawei Y9s and a Ryzen 7 5700X / Radeon RX 6750 XT:

| Stream | FPS | PC decode | PC app CPU (single-core %) |
|---|---|---|---|
| MJPEG 1080p (USB) | 30 | 3 ms (WIC) | 22% |
| H.264 1080p (USB) | 30 | GPU | 23% |
| H.264 720p (USB) | 60 | GPU, 4 ms | — |
| H.264 720p (Wi-Fi) | 30 (4–9 Mbps) | 4–6 ms | — |

Device compatibility reports live in [docs/devices/](docs/devices/). You can generate one from the **Diagnostics** screen in the Android app.

## Building from source

You need the .NET 10 SDK, Visual Studio Build Tools with the C++ workload (for NativeAOT), Android Studio (JDK + Android SDK), and Inno Setup 6 if building the installer.

```powershell
# Android debug APK
android\gradlew.bat assembleDebug
adb install -r android\app\build\outputs\apk\debug\app-debug.apk

# Register virtual camera (one-time, requires admin)
pc\scripts\install-virtual-camera.ps1

# Run PC app
dotnet run --project pc\src\OpenAcam.App

# Tests
dotnet test pc\OpenAcam.slnx
android\gradlew.bat testDebugUnitTest

# Full release installer (outputs to artifacts\)
installer\build.ps1
```

There is also a headless CLI (`pc\src\OpenAcam.Cli`) for testing frame rates, snapshots, camera controls, audio, and the virtual camera without the GUI.

Release APKs are signed using `android\keystore.properties` (`storeFile`, `storePassword`, `keyAlias`, `keyPassword`) or the `OPENACAM_KEYSTORE_FILE`, `OPENACAM_KEYSTORE_PASSWORD`, `OPENACAM_KEY_ALIAS`, and `OPENACAM_KEY_PASSWORD` environment variables.

### Repository layout

- [`android/`](android/) — Android app (Kotlin, Camera2, MediaCodec)
- [`pc/`](pc/) — Windows app (Avalonia), shared core, Windows media decoders, NativeAOT virtual camera, CLI, and tests
- [`installer/`](installer/) — Inno Setup script and build script
- [`docs/`](docs/) — [wire protocol](docs/protocol.md), [design notes](docs/design.md), and device reports

## Credits & License

The virtual camera is based on [VCamNetSample](https://github.com/smourier/VCamNetSample) by Simon Mourier. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for details.

Licensed under the [MIT License](LICENSE). `adb` is not bundled; the installer downloads it directly from Google if selected.
