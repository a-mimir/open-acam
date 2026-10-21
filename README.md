# OpenACam

Use an Android phone (Android 10+) as a webcam for Windows 11, over USB or WiFi.

- **Phone app**: Kotlin + Camera2, streams MJPEG (maximum quality) or H.264 (low bandwidth).
- **PC app**: C# / .NET 10 + Avalonia, registers a native Windows 11 virtual camera that works in OBS, browsers and video-call apps.
- UI available in English and Spanish.

> Status: early development. Not usable as a webcam yet.

## Roadmap

- [x] 0. Camera and encoder diagnostics
- [ ] 1. USB streaming + PC viewer
- [ ] 2. Windows 11 virtual camera
- [ ] 3. WiFi with discovery and PIN pairing
- [ ] 4. Remote camera controls
- [ ] 5. Audio
- [ ] 6. Installer and release

## Documentation

- [Wire protocol](docs/protocol.md)
- [Tested devices](docs/devices/)

## License

[MIT](LICENSE)
