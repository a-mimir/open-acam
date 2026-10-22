package dev.openacam.protocol

import org.json.JSONObject

enum class VideoCodec(val wireName: String) {
    MJPEG("mjpeg"),
    H264("h264");

    companion object {
        fun fromWireName(name: String): VideoCodec? = entries.firstOrNull { it.wireName == name }
    }
}

/** [pin] and [token] are only used over WiFi, see docs/protocol.md "WiFi pairing". */
data class Hello(val protocolVersion: Int, val clientName: String, val pin: String? = null, val token: String? = null) {
    companion object {
        fun parse(json: JSONObject): Hello = Hello(
            protocolVersion = json.optInt("protocolVersion", -1),
            clientName = json.optString("clientName", "PC"),
            pin = json.optString("pin").ifEmpty { null },
            token = json.optString("token").ifEmpty { null },
        )
    }
}

data class StreamConfig(
    val cameraId: String,
    val width: Int,
    val height: Int,
    val fps: Int,
    val codec: VideoCodec,
    val jpegQuality: Int = DEFAULT_JPEG_QUALITY,
    val bitrate: Int = DEFAULT_BITRATE,
    val keyframeIntervalMs: Int = DEFAULT_KEYFRAME_INTERVAL_MS,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("cameraId", cameraId)
        .put("width", width)
        .put("height", height)
        .put("fps", fps)
        .put("codec", codec.wireName)
        .put("jpegQuality", jpegQuality)
        .put("bitrate", bitrate)
        .put("keyframeIntervalMs", keyframeIntervalMs)

    companion object {
        const val DEFAULT_JPEG_QUALITY = 85
        const val DEFAULT_BITRATE = 8_000_000
        const val DEFAULT_KEYFRAME_INTERVAL_MS = 1_000

        /** Parses a START_STREAM payload. Missing optional fields take their defaults. */
        fun parse(json: JSONObject): StreamConfig {
            val codecName = json.optString("codec")
            val codec = VideoCodec.fromWireName(codecName) ?: throw InvalidConfigException("Unknown codec '$codecName'")
            if (!json.has("cameraId") || !json.has("width") || !json.has("height") || !json.has("fps")) {
                throw InvalidConfigException("cameraId, width, height and fps are required")
            }
            return StreamConfig(
                cameraId = json.getString("cameraId"),
                width = json.getInt("width"),
                height = json.getInt("height"),
                fps = json.getInt("fps"),
                codec = codec,
                jpegQuality = json.optInt("jpegQuality", DEFAULT_JPEG_QUALITY),
                bitrate = json.optInt("bitrate", DEFAULT_BITRATE),
                keyframeIntervalMs = json.optInt("keyframeIntervalMs", DEFAULT_KEYFRAME_INTERVAL_MS),
            )
        }
    }
}

class InvalidConfigException(message: String) : Exception(message)
