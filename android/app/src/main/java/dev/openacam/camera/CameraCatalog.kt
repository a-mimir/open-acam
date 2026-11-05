package dev.openacam.camera

import org.json.JSONArray
import org.json.JSONObject

data class VideoSize(val width: Int, val height: Int) {
    override fun toString(): String = "${width}x$height"
}

data class FpsRange(val lower: Int, val upper: Int) {
    val isFixed: Boolean get() = lower == upper
}

/** A constrained high-speed mode: only preview and encoder surfaces, so it can feed H.264 but not MJPEG. */
data class HighSpeedMode(val size: VideoSize, val range: FpsRange)

data class CameraMode(
    val size: VideoSize,
    val mjpegFps: List<Int>,
    val h264RegularFps: List<Int>,
    /** Rates reachable only through a high-speed session. */
    val h264HighSpeedFps: List<Int>,
) {
    val h264Fps: List<Int> get() = (h264RegularFps + h264HighSpeedFps).distinct().sorted()
}

data class CameraInfo(
    val id: String,
    /** Protocol name: back, front, external or unknown. */
    val facing: String,
    val sensorOrientation: Int,
    val modes: List<CameraMode>,
    val highSpeedModes: List<HighSpeedMode>,
    val supportsContinuousVideoFocus: Boolean,
    val controls: ControlCapabilities = ControlCapabilities(),
    val zoomMethod: ZoomMethod = ZoomMethod(),
    /** Sizes a preview surface (SurfaceTexture) can take, for the phone screen. */
    val previewSizes: List<VideoSize> = emptyList(),
) {
    /**
     * A preview size for the phone screen: the stream's aspect ratio, at most 1280 wide, so the session
     * stays within the guaranteed PREVIEW + RECORD combinations.
     */
    fun previewSizeFor(stream: VideoSize): VideoSize? {
        val small = previewSizes.filter { it.width in 320..MAX_PREVIEW_WIDTH }
        return small.filter { it.width.toLong() * stream.height == it.height.toLong() * stream.width }.maxByOrNull { it.width }
            ?: small.firstOrNull { it == VideoSize(1280, 720) }
            ?: small.maxByOrNull { it.width }
    }

    private companion object {
        const val MAX_PREVIEW_WIDTH = 1280
    }
}

/** What the phone can stream, read once when the server starts. */
class CameraCatalog(
    val cameras: List<CameraInfo>,
    /** Name of the H.264 encoder to use, or null when the phone has none. */
    val h264EncoderName: String?,
    val maxBitrate: Int,
) {
    fun toCapabilitiesJson(): JSONObject {
        val cameraArray = JSONArray()
        for (camera in cameras) {
            val modes = JSONArray()
            for (mode in camera.modes) {
                val json = JSONObject().put("width", mode.size.width).put("height", mode.size.height)
                if (mode.mjpegFps.isNotEmpty()) json.put("mjpeg", JSONArray(mode.mjpegFps))
                if (h264EncoderName != null && mode.h264Fps.isNotEmpty()) json.put("h264", JSONArray(mode.h264Fps))
                modes.put(json)
            }
            cameraArray.put(
                JSONObject()
                    .put("id", camera.id)
                    .put("facing", camera.facing)
                    .put("sensorOrientation", camera.sensorOrientation)
                    .put("modes", modes),
            )
        }
        return JSONObject().put("cameras", cameraArray)
    }
}

object CameraModes {

    /** Sizes offered to the PC. Sensors list many odd sizes; webcams only need the usual ones. */
    val STANDARD_SIZES = listOf(
        VideoSize(3840, 2160),
        VideoSize(2560, 1440),
        VideoSize(1920, 1080),
        VideoSize(1600, 1200),
        VideoSize(1440, 1080),
        VideoSize(1280, 960),
        VideoSize(1280, 720),
        VideoSize(1024, 768),
        VideoSize(960, 540),
        VideoSize(800, 600),
        VideoSize(640, 480),
        VideoSize(640, 360),
    )

    /** High-speed rates above this one are also offered capped to it by the encoder (e.g. 120 → 60). */
    const val CAPPED_RATE = 60

    private const val FPS_TOLERANCE = 0.5

    /**
     * @param fixedRates frame rates with a fixed AE target range such as 30-30.
     * @param yuvMaxFps highest declared rate per size for YUV output (MJPEG source).
     * @param encoderMaxFps highest declared rate per size for the encoder surface (regular H.264).
     */
    fun build(
        fixedRates: List<Int>,
        yuvMaxFps: Map<VideoSize, Double>,
        encoderMaxFps: Map<VideoSize, Double>,
        encoderSupports: (VideoSize) -> Boolean,
        highSpeedModes: List<HighSpeedMode>,
    ): List<CameraMode> = STANDARD_SIZES.mapNotNull { size ->
        val mjpeg = ratesUpTo(fixedRates, yuvMaxFps[size])
        val encodable = encoderSupports(size)
        val regular = if (encodable) ratesUpTo(fixedRates, encoderMaxFps[size]) else emptyList()
        val highSpeed = if (encodable) highSpeedRates(size, highSpeedModes, regular.maxOrNull() ?: 0) else emptyList()
        if (mjpeg.isEmpty() && regular.isEmpty() && highSpeed.isEmpty()) {
            null
        } else {
            CameraMode(size, mjpeg, regular, highSpeed)
        }
    }

    private fun ratesUpTo(fixedRates: List<Int>, maxFps: Double?): List<Int> =
        if (maxFps == null) emptyList() else fixedRates.filter { it <= maxFps + FPS_TOLERANCE }.distinct().sorted()

    private fun highSpeedRates(size: VideoSize, modes: List<HighSpeedMode>, regularMax: Int): List<Int> {
        val rates = sortedSetOf<Int>()
        modes.filter { it.size == size && it.range.isFixed }.forEach { mode ->
            val rate = mode.range.upper
            if (rate > regularMax) rates += rate
            if (rate > CAPPED_RATE && CAPPED_RATE > regularMax) rates += CAPPED_RATE
        }
        return rates.toList()
    }
}
