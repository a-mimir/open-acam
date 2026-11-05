# OpenACam

<img src="docs/images/openacam-icon.png" alt="" width="96" align="right">

Use an Android phone (Android 10+) as a webcam and microphone for Windows 11, over USB or WiFi.

- **Phone app**: Kotlin + Camera2, streams MJPEG (maximum quality) or H.264 (low bandwidth), and the microphone.
- **PC app**: C# / .NET 10 + Avalonia, registers a native Windows 11 virtual camera that works in OBS, browsers and video-call apps.
- Camera controls from the PC: exposure, ISO and shutter, white balance, focus, zoom, flashlight, anti-flicker, stabilization.
- UI in English and Spanish, light and dark themes.

> Status: early development, tested on one phone (Huawei Y9s).

## Install

1. Run `OpenACam-Setup-<version>.exe` (Windows 11, x64). It installs the PC app and the virtual camera, and can download adb from Google for USB connections.
2. Phone app:
   - **USB**: turn on USB debugging on the phone, plug it in and press **Connect** in OpenACam. If the phone lacks the app, OpenACam offers to install it.
   - **Otherwise**: copy `phone\OpenACam.apk` from the OpenACam folder to the phone and install it.
3. For WiFi, turn on **Allow WiFi connections** in the phone app settings, pick the phone marked "Wi-Fi" on the PC and type the PIN the phone shows the first time.
4. Pick **OpenACam (Windows Virtual Camera)** in OBS, your browser or your video-call app.
5. Audio: Windows has no virtual microphone without a driver, so the phone's microphone goes through a virtual audio cable. Install [VB-CABLE](https://vb-audio.com/Cable/) (free; Voicemeeter works too): OpenACam enables the microphone option once it finds a cable and plays into it. Then choose "CABLE Output" as the microphone in Zoom, Discord, a browser or OBS.

## Building

| What | How |
|---|---|
| Phone app | `android\gradlew.bat assembleDebug`, then `adb install -r android\app\build\outputs\apk\debug\app-debug.apk` |
| Virtual camera (once, asks for administrator rights) | `pc\scripts\install-virtual-camera.ps1` |
| PC app | `dotnet run --project pc\src\OpenAcam.App` |
| Installer | `installer\build.ps1` (needs Inno Setup 6 and a release signing key, see below) |

Requirements: .NET 10 SDK, Visual Studio Build Tools with the C++ workload (NativeAOT), Android Studio (its JDK and the Android SDK).

The installer signs the phone app with a release key read from `android\keystore.properties` (`storeFile`, `storePassword`, `keyAlias`, `keyPassword`) or the `OPENACAM_KEYSTORE_FILE`, `OPENACAM_KEYSTORE_PASSWORD`, `OPENACAM_KEY_ALIAS` and `OPENACAM_KEY_PASSWORD` environment variables. Neither the key nor that file belongs in the repository.

## Roadmap

- [x] 0. Camera and encoder diagnostics
- [x] 1. USB streaming + PC viewer
- [x] 2. Windows 11 virtual camera
- [x] 3. WiFi with discovery and PIN pairing
- [x] 4. Remote camera controls
- [x] 5. Audio
- [ ] 6. Installer and release

## Documentation

- [Wire protocol](docs/protocol.md)
- [Design](docs/design.md)
- [Tested devices](docs/devices/)

## License

[MIT](LICENSE). See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for included and adapted third-party code. adb is not included: the installer downloads it from Google.
