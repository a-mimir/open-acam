<div align="center">

<img src="docs/images/openacam-icon.png" alt="OpenACam logo" width="112">

# OpenACam

**Turn your Android phone into a webcam and microphone for Windows 11, over USB or WiFi.**

[![License: MIT](https://img.shields.io/badge/license-MIT-A78BFA)](LICENSE)
![Windows 11](https://img.shields.io/badge/Windows-11-0078D4?logo=windows11&logoColor=white)
![Android 10+](https://img.shields.io/badge/Android-10%2B-3DDC84?logo=android&logoColor=white)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![Kotlin](https://img.shields.io/badge/Kotlin-Camera2-7F52FF?logo=kotlin&logoColor=white)
![Status](https://img.shields.io/badge/status-early%20development-F59E0B)

[Features](#features) · [Install](#install) · [How it works](#how-it-works) · [FAQ](#faq) · [Building](#building) · [Roadmap](#roadmap)

<br>

<img src="docs/images/pc-app.png" alt="The OpenACam PC app waiting for a phone" width="840">

</div>

## Features

- 📷 **A real Windows 11 camera.** It shows up as **OpenACam (Windows Virtual Camera)** in OBS, Zoom, Teams, Discord and browsers. It is built on the Windows 11 virtual camera API, so there is no kernel driver to install.
- 🔌 **USB or WiFi.** USB needs no network and has the lowest latency. On WiFi the PC finds the phone by itself, pairs with a PIN once, and encrypts everything with TLS.
- 🎞️ **Up to 1080p at 30 fps, or 720p at 60 fps** on phones with high-speed video. MJPEG gives the best quality over USB; hardware H.264 keeps WiFi light. The PC decodes H.264 on the GPU when it can.
- 🎛️ **Camera controls from the PC:** exposure, ISO and shutter, white balance, focus, zoom, flashlight, anti-flicker and stabilization. They are remembered per phone and camera.
- 🎙️ **The phone's microphone** at 48 kHz, with optional noise suppression, through a virtual audio cable such as VB-CABLE.
- 📱 **Phone screen off, black or with a preview** while streaming. Streaming keeps going with the phone locked.
- 🪶 **Light on resources:** about 1.5% of an 8-core CPU while streaming 1080p30, preview included.
- 🌗 **English and Spanish**, with light and dark themes that follow the system.
- 🆓 **Open source (MIT).** No ads, no watermark, no account, no Google Play services needed on the phone.

## Install

| You need | |
|---|---|
| PC | Windows 11, x64 |
| Phone | Android 10 or later |
| For USB | USB debugging turned on in the phone |
| For the microphone | A virtual audio cable: [VB-CABLE](https://vb-audio.com/Cable/) (free) or Voicemeeter |

1. Download `OpenACam-Setup-<version>.exe` from [Releases](../../releases) and run it. It installs the PC app and the virtual camera, and can download adb from Google for USB connections.
2. Install the phone app:
   - **Over USB:** plug the phone in and press **Connect**. If the phone lacks the app, OpenACam offers to install it.
   - **By hand:** copy `phone\OpenACam.apk` from the OpenACam folder to the phone and open it there.
3. Press **Connect** in OpenACam, then pick **OpenACam (Windows Virtual Camera)** as the camera in your app.

<details>
<summary><b>Turning on USB debugging</b></summary>

1. On the phone, open **Settings → About phone** and tap **Build number** seven times.
2. Open **Developer options** (usually under **Settings → System**) and turn on **USB debugging**.
3. Plug the phone into the PC and accept the prompt that asks to allow this computer.

</details>

<details>
<summary><b>Connecting over WiFi</b></summary>

1. In the phone app settings, turn on **Allow WiFi connections**.
2. On the PC, pick the phone marked **Wi-Fi** in the list and press **Connect**.
3. The first time, type the PIN the phone shows. Later connections need nothing else.

If the phone is not found (some phones ignore network discovery while asleep), type its IP address in **Phone IP address for WiFi**.

</details>

<details>
<summary><b>Using the phone's microphone</b></summary>

Windows cannot create a microphone without a signed kernel driver, so OpenACam plays the phone's microphone into a virtual audio cable:

1. Install [VB-CABLE](https://vb-audio.com/Cable/). OpenACam notices it within seconds and turns on the option in the **Audio** tab.
2. Turn on **Use the phone's microphone**. The cable is already chosen as the output.
3. In Zoom, Discord, your browser or OBS, choose **CABLE Output** as the microphone.

</details>

## How it works

```mermaid
flowchart LR
    subgraph phone["📱 Phone"]
        camera["Camera2"] --> encoder["MJPEG / H.264 encoder"]
        mic["Microphone"] --> pcm["48 kHz PCM"]
    end
    subgraph pc["💻 Windows 11 PC"]
        app["OpenACam app<br/>decode · preview · controls"]
        vcam["Virtual camera<br/>(Frame Server)"]
        cable["Virtual audio cable"]
    end
    encoder -- "USB (adb) or WiFi (TLS)" --> app
    pcm --> app
    app -- "frames" --> vcam
    app -- "audio" --> cable
    vcam --> apps["OBS · Zoom · Teams · browsers"]
    cable --> apps
```

The phone runs a small server in a foreground service. The PC connects through `adb forward` over USB, or over the local network with TLS and a pinned certificate. Video, audio and control messages share one connection; the [wire protocol](docs/protocol.md) is documented.

The PC app decodes with the codecs built into Windows (WIC for MJPEG, Media Foundation for H.264), shows the preview and feeds the virtual camera. The virtual camera is a small media source that Windows loads in its Frame Server service. While no phone is connected it shows a "waiting for phone" picture instead of failing.

### Measured performance

Measured with a Huawei Y9s and a Ryzen 7 5700X / Radeon RX 6750 XT PC. Your numbers will vary.

| Stream | Frame rate | PC decoding | PC app CPU (share of one core) |
|---|---|---|---|
| MJPEG 1080p over USB | 30 fps | 3 ms (WIC) | 22% |
| H.264 1080p over USB | 30 fps | GPU | 23% |
| H.264 720p over USB | 60 fps | GPU, 4 ms | |
| H.264 720p over WiFi | 30 fps at 4-9 Mbps | 4-6 ms | |

Tested phones are listed in [docs/devices](docs/devices/). Reports from other phones are very welcome: the phone app's **Diagnostics** screen produces one.

## FAQ

<details>
<summary><b>The camera does not appear in my app</b></summary>

Keep the OpenACam PC app open: Windows lists the virtual camera while it runs. Some apps only look for cameras when they start, so restart them after opening OpenACam.

</details>

<details>
<summary><b>Does my video go through the internet?</b></summary>

No. Over USB it travels through the cable. Over WiFi it stays on your local network, encrypted with TLS, and only paired PCs can connect.

</details>

<details>
<summary><b>Why does the microphone need VB-CABLE?</b></summary>

Windows has an API for virtual cameras, but none for virtual microphones: those need a kernel driver signed by Microsoft. A free virtual cable does the job today. A driver of OpenACam's own may come later.

</details>

<details>
<summary><b>Can the phone stay locked?</b></summary>

Yes. Streaming runs in a foreground service, so the phone can be locked with its screen off. You can also choose to keep the screen black or to show a preview while streaming.

</details>

## Building

| Part | Command |
|---|---|
| Phone app | `android\gradlew.bat assembleDebug`, then `adb install -r android\app\build\outputs\apk\debug\app-debug.apk` |
| Virtual camera (once, asks for administrator rights) | `pc\scripts\install-virtual-camera.ps1` |
| PC app | `dotnet run --project pc\src\OpenAcam.App` |
| Tests | `dotnet test pc\OpenAcam.slnx` and `android\gradlew.bat testDebugUnitTest` |
| Installer | `installer\build.ps1` (needs Inno Setup 6 and a release signing key, see below) |

Requirements: .NET 10 SDK, Visual Studio Build Tools with the C++ workload (for NativeAOT), and Android Studio (its JDK and the Android SDK).

`openacam-cli` (`pc\src\OpenAcam.Cli`) streams from a phone without the UI, for testing: frame rates, snapshots, camera controls, audio and the virtual camera.

The installer signs the phone app with a release key read from `android\keystore.properties` (`storeFile`, `storePassword`, `keyAlias`, `keyPassword`) or from the `OPENACAM_KEYSTORE_FILE`, `OPENACAM_KEYSTORE_PASSWORD`, `OPENACAM_KEY_ALIAS` and `OPENACAM_KEY_PASSWORD` environment variables. Neither the key nor that file belongs in the repository.

| Folder | Contents |
|---|---|
| [`android/`](android/) | Phone app: Kotlin, Camera2, MediaCodec |
| [`pc/`](pc/) | PC app (Avalonia), shared core, Windows media code, virtual camera, CLI and tests |
| [`installer/`](installer/) | Inno Setup script and release build |
| [`docs/`](docs/) | [Protocol](docs/protocol.md), [design system](docs/design.md), device reports |

## Roadmap

- [x] Camera and encoder diagnostics
- [x] USB streaming and the PC viewer
- [x] Windows 11 virtual camera
- [x] WiFi with discovery and PIN pairing
- [x] Camera controls from the PC
- [x] Microphone
- [ ] Installer and first public release
- [ ] Later: a PC app for Linux (v4l2loopback), a virtual microphone of its own

## Acknowledgements

The virtual camera builds on [VCamNetSample](https://github.com/smourier/VCamNetSample) by Simon Mourier. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for included and adapted third-party code.

## License

[MIT](LICENSE). adb is not included: the installer downloads it from Google.
