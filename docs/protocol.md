# OpenACam wire protocol

Version: **1** (draft, implemented in phase 1).

This document is the source of truth for `android/` and `pc/`. Any change updates both sides and this file. Breaking changes bump `protocolVersion`.

## Transport

The phone is the server, the PC is the client. Both transports carry the same byte stream.

- **USB**: the phone listens on the abstract Unix socket **`openacam`**. The PC runs `adb forward tcp:0 localabstract:openacam` (adb prints the allocated local port) and connects to `127.0.0.1:<localPort>`.
  - The phone only accepts peers whose uid is `shell` (2000, adbd) or `root` (0). Other apps on the phone cannot connect, so USB needs no PIN.
- **WiFi**: TLS over TCP port **47800** (only while "Allow WiFi connections" is on in the phone settings). See [WiFi pairing](#wifi-pairing).
- One client at a time, USB or WiFi. A second connection gets `ERROR` with code `busy` and is closed.
- The PC can open the phone app and start the server with `adb shell am start -n dev.openacam/.ui.MainActivity --ez dev.openacam.extra.START_SERVER true`.

## Framing

All integers are big-endian. Every message has an 8-byte header followed by the payload:

| Offset | Size | Field |
|---|---|---|
| 0 | 1 | `type` (u8) |
| 1 | 1 | `flags` (u8, meaning depends on the type, 0 when unused) |
| 2 | 2 | reserved, must be 0 |
| 4 | 4 | `payloadLength` (u32, max 16 MiB) |
| 8 | n | payload |

- Receivers skip messages with an unknown `type` (read and discard the payload), so new message types can be added without breaking older peers.
- A `payloadLength` above the maximum is a protocol error: close the connection.
- Control messages carry a UTF-8 JSON object. Unknown JSON fields are ignored.

## Messages

### Control (JSON payload)

| Type | Name | Direction | Payload |
|---|---|---|---|
| `0x01` | `HELLO` | PC → phone | `{"protocolVersion":1,"clientName":"DESKTOP-1","pin":"123456","token":"..."}` (`pin`/`token` only over WiFi) |
| `0x02` | `HELLO_ACK` | phone → PC | `{"protocolVersion":1,"appVersion":"0.1.0","manufacturer":"HUAWEI","model":"JKM-LX3","androidSdk":29,"phoneId":"...","pairingToken":"..."}` |
| `0x03` | `ERROR` | both | `{"code":"busy","message":"..."}` |
| `0x04` | `GET_CAPABILITIES` | PC → phone | `{}` |
| `0x05` | `CAPABILITIES` | phone → PC | see below |
| `0x06` | `START_STREAM` | PC → phone | see below |
| `0x07` | `STOP_STREAM` | PC → phone | `{}` |
| `0x08` | `STREAM_STARTED` | phone → PC | the effective configuration (same shape as `START_STREAM`) |
| `0x09` | `SET_CONTROLS` | PC → phone | the camera controls to change, see [Camera controls](#camera-controls) |
| `0x0A` | `PING` | both | `{"t":<sender monotonic ms>}` |
| `0x0B` | `PONG` | both | echoes the `PING` payload |
| `0x0C` | `CONTROLS_STATE` | phone → PC | available controls and their current values, see [Camera controls](#camera-controls) |
| `0x0D` | `START_AUDIO` | PC → phone | `{"noiseSuppression":true}`, see [Audio](#audio) |
| `0x0E` | `STOP_AUDIO` | PC → phone | `{}` |

`ERROR.code` values: `busy`, `unsupported_version`, `auth_failed`, `pin_required`, `invalid_pin`, `invalid_config`, `camera_error`, `encoder_error`, `microphone_denied`, `audio_error`, `internal`. `message` is English, for logs only; the PC maps `code` to a localized text.

`HELLO_ACK.phoneId` is a random id generated once per phone installation. `pairingToken` is only present right after a successful PIN pairing.

`CAPABILITIES`:

```json
{
  "cameras": [
    {
      "id": "0",
      "facing": "back",
      "sensorOrientation": 90,
      "modes": [
        { "width": 1280, "height": 720, "mjpeg": [15, 20, 25, 30], "h264": [15, 20, 25, 30, 60, 120] },
        { "width": 1920, "height": 1080, "mjpeg": [15, 20, 25, 30], "h264": [15, 20, 25, 30] }
      ]
    }
  ]
}
```

- `facing`: `back`, `front`, `external` or `unknown`.
- Each mode lists the frame rates available per codec. A codec missing from a mode is not available at that size. H.264 can reach higher rates than MJPEG because it may use a constrained high-speed camera session.
- Only standard video sizes are listed (for example 640x480, 1280x720, 1920x1080), not every size the sensor supports.

`START_STREAM`:

```json
{
  "cameraId": "0",
  "width": 1280,
  "height": 720,
  "fps": 60,
  "codec": "mjpeg",
  "jpegQuality": 90,
  "bitrate": 12000000,
  "keyframeIntervalMs": 1000,
  "controls": { "zoom": 1.5, "awbMode": "daylight" }
}
```

- `jpegQuality` applies to `mjpeg`, `bitrate` and `keyframeIntervalMs` to `h264`.
- `controls` is optional, with the shape of `SET_CONTROLS`: it is applied from the first frame.
- The phone may adjust values it cannot honor; `STREAM_STARTED` reports what is actually used.
- Sending `START_STREAM` while streaming reconfigures the stream.

### Media (binary payload)

| Type | Name | Direction | Payload |
|---|---|---|---|
| `0x20` | `VIDEO_CONFIG` | phone → PC | JSON: `{"codec":"h264","width":1280,"height":720,"fps":60,"rotation":0}` |
| `0x21` | `VIDEO_FRAME` | phone → PC | `ptsUs` (i64) followed by the frame data |
| `0x22` | `REQUEST_KEYFRAME` | PC → phone | JSON `{}` |
| `0x30` | `AUDIO_CONFIG` | phone → PC | JSON: `{"codec":"pcm_s16le","sampleRate":48000,"channels":1,"noiseSuppression":true}` |
| `0x31` | `AUDIO_FRAME` | phone → PC | `ptsUs` (i64) followed by the samples |

`VIDEO_FRAME` flags:

| Bit | Name | Meaning |
|---|---|---|
| 0 | `KEYFRAME` | the frame can be decoded on its own |
| 1 | `CODEC_CONFIG` | H.264 SPS/PPS, no picture |

Frame data:

- `mjpeg`: one complete JPEG image (SOI to EOI). Every frame has `KEYFRAME` set.
- `h264`: one access unit in Annex-B format (`00 00 00 01` start codes).

`rotation` is the clockwise rotation in degrees (0, 90, 180, 270) the PC applies to get an upright image. Mirroring is a PC-side setting. Frames are sent in the sensor's native landscape orientation; in protocol version 1 the phone always reports `rotation: 0` and the user rotates on the PC.

## Session flow

1. The PC connects and sends `HELLO`.
2. The phone answers `HELLO_ACK`, or `ERROR` and closes (`unsupported_version`, `auth_failed`, `busy`).
3. The PC sends `GET_CAPABILITIES` and receives `CAPABILITIES`.
4. The PC sends `START_STREAM`. The phone answers `STREAM_STARTED`, then `VIDEO_CONFIG`, then `CONTROLS_STATE`, then `VIDEO_FRAME` messages. For H.264 the first frame is `CODEC_CONFIG`, followed by a keyframe.
5. Both sides send `PING` every 2 s. A peer that receives nothing for 10 s closes the connection.

## Camera controls

Controls belong to the running stream: every `START_STREAM` starts from the defaults below, plus its optional `controls`. `SET_CONTROLS` changes them while streaming. Both carry only the fields to change; the others keep their values.

```json
{ "exposureMode": "manual", "iso": 400, "exposureTimeNs": 10000000, "zoom": 2.0 }
```

| Field | Values | Default | Meaning |
|---|---|---|---|
| `exposureCompensation` | integer steps | `0` | Auto-exposure bias, in steps of `available.exposureCompensation.step` EV. |
| `aeLock` | boolean | `false` | Freezes auto exposure. |
| `exposureMode` | `auto`, `manual` | `auto` | `manual` turns auto exposure off and uses `iso` and `exposureTimeNs`. Switching to `manual` without them starts from the last measured values. |
| `iso` | integer | - | Sensor sensitivity in manual exposure. |
| `exposureTimeNs` | integer | - | Exposure time in manual exposure, at most one frame duration. |
| `awbMode` | `auto`, `incandescent`, `fluorescent`, `warm-fluorescent`, `daylight`, `cloudy-daylight`, `twilight`, `shade` | `auto` | White balance preset. |
| `awbLock` | boolean | `false` | Freezes auto white balance. |
| `focusMode` | `auto`, `manual` | `auto` | `auto` is continuous video autofocus. `manual` uses `focusDistance`; switching without it starts from the last measured distance. |
| `focusDistance` | number | - | Diopters (1 / meters): `0` is infinity, larger is closer, up to `available.focusDistance.max`. |
| `zoom` | number | `1.0` | Zoom factor within `available.zoom`. |
| `torch` | boolean | `false` | Flashlight on. |
| `antibanding` | `auto`, `50hz`, `60hz`, `off` | `auto` | Avoids flicker under mains lighting. |
| `stabilization` | boolean | `false` | Electronic video stabilization (crops the image). |

The phone answers every `SET_CONTROLS`, and every `START_STREAM` after `VIDEO_CONFIG`, with `CONTROLS_STATE`. Without a running stream `SET_CONTROLS` gets `ERROR invalid_config`.

```json
{
  "available": {
    "exposureCompensation": { "min": -8, "max": 8, "step": 0.5 },
    "aeLock": true,
    "manualExposure": { "isoMin": 50, "isoMax": 3200, "exposureTimeMinNs": 100000, "exposureTimeMaxNs": 33333333 },
    "awbModes": ["auto", "incandescent", "fluorescent", "daylight", "cloudy-daylight"],
    "awbLock": true,
    "focusDistance": { "max": 14.0 },
    "zoom": { "min": 1.0, "max": 6.0 },
    "torch": true,
    "antibandingModes": ["auto", "50hz", "60hz"],
    "stabilization": true
  },
  "values": {
    "exposureCompensation": 0, "aeLock": false, "exposureMode": "auto", "awbMode": "auto", "awbLock": false,
    "focusMode": "auto", "zoom": 1.0, "torch": false, "antibanding": "auto", "stabilization": false
  },
  "measured": { "iso": 400, "exposureTimeNs": 16666666, "focusDistance": 2.5 }
}
```

- `available` lists what this camera and stream allow; a missing field (or `false`) means the control cannot be used. Constrained high-speed streams (H.264 above 30 fps on the reference phone) only allow `exposureCompensation`, `aeLock`, `awbLock` and `zoom`.
- `values` are the effective values: requests the camera cannot honor are clamped or ignored. `iso`, `exposureTimeNs` and `focusDistance` appear once they are set.
- `measured` holds the latest values reported by the camera (what auto exposure and autofocus chose). It is absent before the first frame.

## Audio

The phone's microphone, independent of the video: `START_AUDIO` works with or without a running video stream.

1. The PC sends `START_AUDIO`. The phone answers `AUDIO_CONFIG`, then `AUDIO_FRAME` messages; or `ERROR` with `microphone_denied` (the app lacks the microphone permission) or `audio_error` (the microphone cannot be opened). Sending `START_AUDIO` again restarts the capture with the new options.
2. `STOP_AUDIO`, or closing the connection, stops the capture.

- `noiseSuppression: true` records through the phone's voice processing (noise suppression, and echo cancellation and gain control where the phone applies them); `false` records the plain microphone, tuned for video recording.
- `pcm_s16le`: signed 16-bit **little-endian** PCM (unlike the big-endian headers), channels interleaved. Each `AUDIO_FRAME` carries 10 ms (480 samples per channel at 48 kHz).
- `ptsUs` is the capture time of the first sample, in microseconds of the phone's boot-time clock. In protocol version 1 the PC plays audio and video as they arrive and does not align them by timestamp.
- The phone queues at most 200 ms of audio for sending and drops the oldest frames beyond that.

## WiFi pairing

Anyone on the network can reach the WiFi port, so WiFi sessions are encrypted and authenticated:

1. **Discovery**: the phone advertises the mDNS/DNS-SD service `_openacam._tcp.local` with TXT records `id` (phone id), `model` and `proto` (protocol version). The PC sends one-shot queries (RFC 6762 section 5.1) from an ephemeral port, to the multicast group and also by unicast to the addresses of phones it paired with before: some phones (EMUI) drop multicast while the screen is off, even under a multicast lock, but still answer unicast. An IP address can also be typed in.
2. **TLS**: the phone presents a self-signed certificate whose key lives in the Android keystore. On the first connection the PC accepts any certificate; afterwards it only accepts the SHA-256 fingerprint it stored when pairing.
3. **First pairing**: the phone shows a 6-digit PIN. `HELLO` without a valid `token` and without `pin` gets `ERROR pin_required`; the PC asks the user for the PIN and reconnects with `pin`. A wrong PIN gets `invalid_pin`; after 3 wrong PINs the phone shows a new one. On success `HELLO_ACK` carries a `pairingToken` and the phone shows a new PIN for the next pairing.
4. **Later connections**: `HELLO` carries the `token`. The phone stores only a hash of each token; "Forget paired PCs" on the phone revokes them all.

USB connections skip all of this: they only reach the phone through adb.

## Latency rules

- The phone keeps at most 2 encoded frames queued per connection. When the queue is full it drops the oldest frame.
- H.264: after dropping a frame, the phone drops frames until the next keyframe and requests a sync frame from the encoder.
- The PC sends `REQUEST_KEYFRAME` when it starts decoding or detects a decode error.
