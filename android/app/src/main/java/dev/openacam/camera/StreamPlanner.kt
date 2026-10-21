package dev.openacam.camera

import dev.openacam.protocol.InvalidConfigException
import dev.openacam.protocol.StreamConfig
import dev.openacam.protocol.VideoCodec

enum class SessionKind { REGULAR, HIGH_SPEED }

data class StreamPlan(
    val camera: CameraInfo,
    /** The effective configuration, reported to the PC in STREAM_STARTED. */
    val config: StreamConfig,
    val sessionKind: SessionKind,
    val fpsRange: FpsRange,
    /** Rate the encoder input is limited to when the session runs faster than [config] fps. */
    val encoderFpsCap: Int?,
)

/** Turns a START_STREAM request into a camera session plan, adjusting values the phone cannot honor. */
object StreamPlanner {

    const val MIN_BITRATE = 500_000
    private const val MIN_KEYFRAME_INTERVAL_MS = 100
    private const val MAX_KEYFRAME_INTERVAL_MS = 10_000

    fun plan(request: StreamConfig, catalog: CameraCatalog): StreamPlan {
        val camera = catalog.cameras.firstOrNull { it.id == request.cameraId }
            ?: throw InvalidConfigException("Unknown camera '${request.cameraId}'")
        val size = VideoSize(request.width, request.height)
        val mode = camera.modes.firstOrNull { it.size == size }
            ?: throw InvalidConfigException("Camera ${camera.id} does not offer $size")
        if (request.codec == VideoCodec.H264 && catalog.h264EncoderName == null) {
            throw InvalidConfigException("This phone has no H.264 encoder")
        }
        val rates = when (request.codec) {
            VideoCodec.MJPEG -> mode.mjpegFps
            VideoCodec.H264 -> mode.h264Fps
        }
        if (rates.isEmpty()) throw InvalidConfigException("${request.codec.wireName} is not available at $size")

        // Closest rate not above the request; the lowest one if the request is below all of them.
        val fps = rates.filter { it <= request.fps }.maxOrNull() ?: rates.min()
        val config = request.copy(
            fps = fps,
            jpegQuality = request.jpegQuality.coerceIn(1, 100),
            bitrate = request.bitrate.coerceIn(MIN_BITRATE, maxOf(MIN_BITRATE, catalog.maxBitrate)),
            keyframeIntervalMs = request.keyframeIntervalMs.coerceIn(MIN_KEYFRAME_INTERVAL_MS, MAX_KEYFRAME_INTERVAL_MS),
        )

        if (request.codec == VideoCodec.H264 && fps !in mode.h264RegularFps) {
            val highSpeed = camera.highSpeedModes
                .filter { it.size == size && it.range.isFixed && it.range.upper >= fps }
                .minByOrNull { it.range.upper }
                ?: throw InvalidConfigException("No high-speed mode for $size at $fps fps")
            return StreamPlan(
                camera = camera,
                config = config,
                sessionKind = SessionKind.HIGH_SPEED,
                fpsRange = highSpeed.range,
                encoderFpsCap = fps.takeIf { it < highSpeed.range.upper },
            )
        }
        return StreamPlan(camera, config, SessionKind.REGULAR, FpsRange(fps, fps), encoderFpsCap = null)
    }
}
