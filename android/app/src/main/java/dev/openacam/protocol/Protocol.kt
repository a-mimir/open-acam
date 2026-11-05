package dev.openacam.protocol

/** Constants of the wire protocol. See docs/protocol.md, which is the source of truth. */
object Protocol {
    const val VERSION = 1
    const val SOCKET_NAME = "openacam"
    const val WIFI_PORT = 47800
    const val MDNS_SERVICE_TYPE = "_openacam._tcp"
    const val HEADER_SIZE = 8
    const val MAX_PAYLOAD = 16 * 1024 * 1024
    const val PING_INTERVAL_MS = 2_000L
    const val TIMEOUT_MS = 10_000L
}

object MessageType {
    const val HELLO = 0x01
    const val HELLO_ACK = 0x02
    const val ERROR = 0x03
    const val GET_CAPABILITIES = 0x04
    const val CAPABILITIES = 0x05
    const val START_STREAM = 0x06
    const val STOP_STREAM = 0x07
    const val STREAM_STARTED = 0x08
    const val SET_CONTROLS = 0x09
    const val PING = 0x0A
    const val PONG = 0x0B
    const val CONTROLS_STATE = 0x0C
    const val START_AUDIO = 0x0D
    const val STOP_AUDIO = 0x0E
    const val VIDEO_CONFIG = 0x20
    const val VIDEO_FRAME = 0x21
    const val REQUEST_KEYFRAME = 0x22
    const val AUDIO_CONFIG = 0x30
    const val AUDIO_FRAME = 0x31
}

/** Flags of [MessageType.VIDEO_FRAME]. */
object FrameFlags {
    const val KEYFRAME = 0x01
    const val CODEC_CONFIG = 0x02
}

object ErrorCode {
    const val BUSY = "busy"
    const val UNSUPPORTED_VERSION = "unsupported_version"
    const val AUTH_FAILED = "auth_failed"
    const val PIN_REQUIRED = "pin_required"
    const val INVALID_PIN = "invalid_pin"
    const val INVALID_CONFIG = "invalid_config"
    const val CAMERA_ERROR = "camera_error"
    const val ENCODER_ERROR = "encoder_error"
    const val MICROPHONE_DENIED = "microphone_denied"
    const val AUDIO_ERROR = "audio_error"
    const val INTERNAL = "internal"
}

class ProtocolException(message: String) : Exception(message)
