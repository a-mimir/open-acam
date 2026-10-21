# OpenACam wire protocol

Version: **1** (draft, implemented in phase 1).

This document is the source of truth for `android/` and `pc/`. Any change updates both sides and this file. Breaking changes bump `protocolVersion`.

## Transport

The phone is the server, the PC is the client. Both transports carry the same byte stream.

- **USB**: the phone listens on the abstract Unix socket **`openacam`**. The PC runs `adb forward tcp:0 localabstract:openacam` (adb prints the allocated local port) and connects to `127.0.0.1:<localPort>`.
  - The phone only accepts peers whose uid is `shell` (2000, adbd) or `root` (0). Other apps on the phone cannot connect, so USB needs no PIN.
- **WiFi** (phase 3): TCP port **47800**, discovered through mDNS service type `_openacam._tcp`, protected by PIN pairing.
- One client at a time. A second connection gets `ERROR` with code `busy` and is closed.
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
| `0x01` | `HELLO` | PC → phone | `{"protocolVersion":1,"clientName":"OpenACam PC 0.1.0","pin":"123456"}` (`pin` only over WiFi) |
| `0x02` | `HELLO_ACK` | phone → PC | `{"protocolVersion":1,"appVersion":"0.1.0","manufacturer":"HUAWEI","model":"JKM-LX3","androidSdk":29}` |
| `0x03` | `ERROR` | both | `{"code":"busy","message":"..."}` |
| `0x04` | `GET_CAPABILITIES` | PC → phone | `{}` |
| `0x05` | `CAPABILITIES` | phone → PC | see below |
| `0x06` | `START_STREAM` | PC → phone | see below |
| `0x07` | `STOP_STREAM` | PC → phone | `{}` |
| `0x08` | `STREAM_STARTED` | phone → PC | the effective configuration (same shape as `START_STREAM`) |
| `0x09` | `SET_CONTROLS` | PC → phone | phase 4 |
| `0x0A` | `PING` | both | `{"t":<sender monotonic ms>}` |
| `0x0B` | `PONG` | both | echoes the `PING` payload |

`ERROR.code` values: `busy`, `unsupported_version`, `auth_failed`, `invalid_config`, `camera_error`, `encoder_error`, `internal`. `message` is English, for logs only; the PC maps `code` to a localized text.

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
  "keyframeIntervalMs": 1000
}
```

- `jpegQuality` applies to `mjpeg`, `bitrate` and `keyframeIntervalMs` to `h264`.
- The phone may adjust values it cannot honor; `STREAM_STARTED` reports what is actually used.
- Sending `START_STREAM` while streaming reconfigures the stream.

### Media (binary payload)

| Type | Name | Direction | Payload |
|---|---|---|---|
| `0x20` | `VIDEO_CONFIG` | phone → PC | JSON: `{"codec":"h264","width":1280,"height":720,"fps":60,"rotation":0}` |
| `0x21` | `VIDEO_FRAME` | phone → PC | `ptsUs` (i64) followed by the frame data |
| `0x22` | `REQUEST_KEYFRAME` | PC → phone | JSON `{}` |
| `0x30` | `AUDIO_CONFIG` | phone → PC | reserved (phase 5) |
| `0x31` | `AUDIO_FRAME` | phone → PC | reserved (phase 5) |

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
4. The PC sends `START_STREAM`. The phone answers `STREAM_STARTED`, then `VIDEO_CONFIG`, then `VIDEO_FRAME` messages. For H.264 the first frame is `CODEC_CONFIG`, followed by a keyframe.
5. Both sides send `PING` every 2 s. A peer that receives nothing for 10 s closes the connection.

## Latency rules

- The phone keeps at most 2 encoded frames queued per connection. When the queue is full it drops the oldest frame.
- H.264: after dropping a frame, the phone drops frames until the next keyframe and requests a sync frame from the encoder.
- The PC sends `REQUEST_KEYFRAME` when it starts decoding or detects a decode error.
