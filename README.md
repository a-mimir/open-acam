# OpenACam

Use an Android phone (Android 10+) as a webcam for Windows 11, over USB or WiFi.

- **Phone app**: Kotlin + Camera2, streams MJPEG (maximum quality) or H.264 (low bandwidth).
- **PC app**: C# / .NET 10 + Avalonia, registers a native Windows 11 virtual camera that works in OBS, browsers and video-call apps.
- UI available in English and Spanish.

> Status: early development. Works over USB as a Windows 11 webcam; no installer yet.

## Trying it

1. Install the phone app: `android\gradlew.bat assembleDebug`, then `adb install -r android\app\build\outputs\apk\debug\app-debug.apk`.
2. Install the virtual camera once (asks for administrator rights): `pc\scripts\install-virtual-camera.ps1`.
3. Run the PC app: `dotnet run --project pc\src\OpenAcam.App`, plug the phone in by USB and press **Connect**.
   For WiFi, turn on **Allow WiFi connections** in the phone app settings, pick the phone marked "Wi-Fi" on the PC and type the PIN the phone shows the first time.
4. Pick **OpenACam (Windows Virtual Camera)** in OBS, your browser or your video-call app.

## Roadmap

- [x] 0. Camera and encoder diagnostics
- [x] 1. USB streaming + PC viewer
- [x] 2. Windows 11 virtual camera
- [x] 3. WiFi with discovery and PIN pairing
- [ ] 4. Remote camera controls
- [ ] 5. Audio
- [ ] 6. Installer and release

## Documentation

- [Wire protocol](docs/protocol.md)
- [Tested devices](docs/devices/)

## License

[MIT](LICENSE). See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for included and adapted third-party code.
