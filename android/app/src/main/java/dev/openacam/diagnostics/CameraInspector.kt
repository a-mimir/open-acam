package dev.openacam.diagnostics

import android.content.Context
import android.graphics.ImageFormat
import android.hardware.camera2.CameraCharacteristics
import android.hardware.camera2.CameraManager
import android.hardware.camera2.CameraMetadata
import android.hardware.camera2.params.StreamConfigurationMap
import android.media.MediaCodec
import android.os.Build
import android.util.Log
import android.util.Range
import android.util.Size

enum class CameraFacing { BACK, FRONT, EXTERNAL, UNKNOWN }

/** Output targets whose sizes and frame durations are reported. */
enum class StreamFormat(val label: String) {
    YUV("YUV_420_888"),
    JPEG("JPEG"),
    ENCODER_SURFACE("MediaCodec"),
}

data class OutputSize(
    val width: Int,
    val height: Int,
    val minFrameDurationNs: Long,
    val stallDurationNs: Long,
) {
    /** Highest frame rate declared for this size when it is the only output, or null if undeclared. */
    val maxFps: Double? get() = if (minFrameDurationNs > 0) 1e9 / minFrameDurationNs else null
}

/** A constrained high-speed video mode. These sessions only accept preview and encoder surfaces. */
data class HighSpeedConfig(val width: Int, val height: Int, val fpsRange: Range<Int>) {
    override fun toString(): String = "${width}x$height @ ${fpsRange.lower}-${fpsRange.upper}"
}

data class CameraReport(
    val id: String,
    /** False when the camera is not in [CameraManager.getCameraIdList] but its characteristics can still be read. */
    val listed: Boolean,
    val facing: CameraFacing,
    val hardwareLevel: String,
    val capabilities: List<String>,
    val sensorOrientation: Int,
    val physicalCameraIds: List<String>,
    val focalLengthsMm: List<Float>,
    val apertures: List<Float>,
    val pixelArraySize: Size?,
    val isoRange: Range<Int>?,
    val exposureTimeRangeNs: Range<Long>?,
    val maxFrameDurationNs: Long?,
    val aeTargetFpsRanges: List<Range<Int>>,
    val aeModes: List<String>,
    val afModes: List<String>,
    val awbModes: List<String>,
    val antibandingModes: List<String>,
    val videoStabilizationModes: List<String>,
    val opticalStabilizationModes: List<String>,
    val noiseReductionModes: List<String>,
    val edgeModes: List<String>,
    val aeCompensationRange: Range<Int>?,
    val aeCompensationStep: String?,
    val maxRegionsAe: Int,
    val maxRegionsAf: Int,
    val maxRegionsAwb: Int,
    val minFocusDistance: Float?,
    val maxDigitalZoom: Float?,
    val zoomRatioRange: Range<Float>?,
    val flashAvailable: Boolean,
    val outputs: Map<StreamFormat, List<OutputSize>>,
    val highSpeedVideo: List<HighSpeedConfig>,
) {
    val hasManualSensor: Boolean get() = "MANUAL_SENSOR" in capabilities
    val hasManualFocus: Boolean get() = (minFocusDistance ?: 0f) > 0f

    fun supportsSize(format: StreamFormat, width: Int, height: Int): Boolean =
        outputs[format].orEmpty().any { it.width == width && it.height == height }

    /** Whether Camera2 declares [width]x[height] at [fps] for video (encoder surface or YUV output). */
    fun declares(width: Int, height: Int, fps: Int): Boolean {
        if (aeTargetFpsRanges.none { it.upper >= fps }) return false
        return listOf(StreamFormat.ENCODER_SURFACE, StreamFormat.YUV).any { format ->
            outputs[format].orEmpty().any {
                it.width == width && it.height == height && (it.maxFps ?: 0.0) >= fps - 0.5
            }
        }
    }
}

/** Reads the static Camera2 characteristics of every camera, including ids the system does not list. */
class CameraInspector(context: Context) {

    private val manager = context.getSystemService(CameraManager::class.java)

    fun inspect(): List<CameraReport> {
        val listedIds = manager.cameraIdList.toList()
        val reports = listedIds.mapNotNull { inspectOrNull(it, listed = true) }.toMutableList()

        // Vendors often hide extra lenses from the id list while still allowing access by id.
        val candidates = (reports.flatMap { it.physicalCameraIds } + (0 until HIDDEN_ID_PROBE_COUNT).map { it.toString() })
            .distinct()
            .filter { it !in listedIds }
        candidates.mapNotNullTo(reports) { inspectOrNull(it, listed = false) }
        return reports
    }

    private fun inspectOrNull(id: String, listed: Boolean): CameraReport? = try {
        inspect(id, listed, manager.getCameraCharacteristics(id))
    } catch (e: Exception) {
        if (listed) Log.w(TAG, "Cannot read characteristics of camera $id", e)
        null
    }

    private fun inspect(id: String, listed: Boolean, c: CameraCharacteristics): CameraReport {
        val map = c.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP)
        return CameraReport(
            id = id,
            listed = listed,
            facing = when (c.get(CameraCharacteristics.LENS_FACING)) {
                CameraMetadata.LENS_FACING_BACK -> CameraFacing.BACK
                CameraMetadata.LENS_FACING_FRONT -> CameraFacing.FRONT
                CameraMetadata.LENS_FACING_EXTERNAL -> CameraFacing.EXTERNAL
                else -> CameraFacing.UNKNOWN
            },
            hardwareLevel = HARDWARE_LEVELS.nameOf(c.get(CameraCharacteristics.INFO_SUPPORTED_HARDWARE_LEVEL)),
            capabilities = c.get(CameraCharacteristics.REQUEST_AVAILABLE_CAPABILITIES).names(CAPABILITIES),
            sensorOrientation = c.get(CameraCharacteristics.SENSOR_ORIENTATION) ?: 0,
            physicalCameraIds = c.physicalCameraIds.sorted(),
            focalLengthsMm = c.get(CameraCharacteristics.LENS_INFO_AVAILABLE_FOCAL_LENGTHS)?.toList().orEmpty(),
            apertures = c.get(CameraCharacteristics.LENS_INFO_AVAILABLE_APERTURES)?.toList().orEmpty(),
            pixelArraySize = c.get(CameraCharacteristics.SENSOR_INFO_PIXEL_ARRAY_SIZE),
            isoRange = c.get(CameraCharacteristics.SENSOR_INFO_SENSITIVITY_RANGE),
            exposureTimeRangeNs = c.get(CameraCharacteristics.SENSOR_INFO_EXPOSURE_TIME_RANGE),
            maxFrameDurationNs = c.get(CameraCharacteristics.SENSOR_INFO_MAX_FRAME_DURATION),
            aeTargetFpsRanges = c.get(CameraCharacteristics.CONTROL_AE_AVAILABLE_TARGET_FPS_RANGES)
                ?.sortedWith(compareBy({ it.upper }, { it.lower }))
                .orEmpty(),
            aeModes = c.get(CameraCharacteristics.CONTROL_AE_AVAILABLE_MODES).names(AE_MODES),
            afModes = c.get(CameraCharacteristics.CONTROL_AF_AVAILABLE_MODES).names(AF_MODES),
            awbModes = c.get(CameraCharacteristics.CONTROL_AWB_AVAILABLE_MODES).names(AWB_MODES),
            antibandingModes = c.get(CameraCharacteristics.CONTROL_AE_AVAILABLE_ANTIBANDING_MODES).names(ANTIBANDING_MODES),
            videoStabilizationModes = c.get(CameraCharacteristics.CONTROL_AVAILABLE_VIDEO_STABILIZATION_MODES)
                .names(VIDEO_STABILIZATION_MODES),
            opticalStabilizationModes = c.get(CameraCharacteristics.LENS_INFO_AVAILABLE_OPTICAL_STABILIZATION)
                .names(OPTICAL_STABILIZATION_MODES),
            noiseReductionModes = c.get(CameraCharacteristics.NOISE_REDUCTION_AVAILABLE_NOISE_REDUCTION_MODES)
                .names(NOISE_REDUCTION_MODES),
            edgeModes = c.get(CameraCharacteristics.EDGE_AVAILABLE_EDGE_MODES).names(EDGE_MODES),
            aeCompensationRange = c.get(CameraCharacteristics.CONTROL_AE_COMPENSATION_RANGE),
            aeCompensationStep = c.get(CameraCharacteristics.CONTROL_AE_COMPENSATION_STEP)?.toString(),
            maxRegionsAe = c.get(CameraCharacteristics.CONTROL_MAX_REGIONS_AE) ?: 0,
            maxRegionsAf = c.get(CameraCharacteristics.CONTROL_MAX_REGIONS_AF) ?: 0,
            maxRegionsAwb = c.get(CameraCharacteristics.CONTROL_MAX_REGIONS_AWB) ?: 0,
            minFocusDistance = c.get(CameraCharacteristics.LENS_INFO_MINIMUM_FOCUS_DISTANCE),
            maxDigitalZoom = c.get(CameraCharacteristics.SCALER_AVAILABLE_MAX_DIGITAL_ZOOM),
            zoomRatioRange = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                c.get(CameraCharacteristics.CONTROL_ZOOM_RATIO_RANGE)
            } else {
                null
            },
            flashAvailable = c.get(CameraCharacteristics.FLASH_INFO_AVAILABLE) == true,
            outputs = map?.let(::outputs).orEmpty(),
            highSpeedVideo = map?.let(::highSpeedVideo).orEmpty(),
        )
    }

    private fun outputs(map: StreamConfigurationMap): Map<StreamFormat, List<OutputSize>> {
        fun collect(sizes: Array<Size>?, minDuration: (Size) -> Long, stall: (Size) -> Long) =
            sizes.orEmpty()
                .sortedByDescending { it.width.toLong() * it.height }
                .map { OutputSize(it.width, it.height, minDuration(it), stall(it)) }

        fun forFormat(format: Int) = collect(
            map.getOutputSizes(format),
            { map.getOutputMinFrameDuration(format, it) },
            { map.getOutputStallDuration(format, it) },
        )

        val encoder = MediaCodec::class.java
        return mapOf(
            StreamFormat.YUV to forFormat(ImageFormat.YUV_420_888),
            StreamFormat.JPEG to forFormat(ImageFormat.JPEG),
            StreamFormat.ENCODER_SURFACE to collect(
                map.getOutputSizes(encoder),
                { map.getOutputMinFrameDuration(encoder, it) },
                { map.getOutputStallDuration(encoder, it) },
            ),
        )
    }

    private fun highSpeedVideo(map: StreamConfigurationMap): List<HighSpeedConfig> =
        map.highSpeedVideoSizes.orEmpty().flatMap { size ->
            runCatching { map.getHighSpeedVideoFpsRangesFor(size).toList() }.getOrDefault(emptyList())
                .map { HighSpeedConfig(size.width, size.height, it) }
        }

    private companion object {
        const val TAG = "CameraInspector"
        const val HIDDEN_ID_PROBE_COUNT = 16

        val HARDWARE_LEVELS = mapOf(
            CameraMetadata.INFO_SUPPORTED_HARDWARE_LEVEL_LEGACY to "LEGACY",
            CameraMetadata.INFO_SUPPORTED_HARDWARE_LEVEL_LIMITED to "LIMITED",
            CameraMetadata.INFO_SUPPORTED_HARDWARE_LEVEL_FULL to "FULL",
            CameraMetadata.INFO_SUPPORTED_HARDWARE_LEVEL_3 to "LEVEL_3",
            CameraMetadata.INFO_SUPPORTED_HARDWARE_LEVEL_EXTERNAL to "EXTERNAL",
        )

        val CAPABILITIES = mapOf(
            0 to "BACKWARD_COMPATIBLE",
            1 to "MANUAL_SENSOR",
            2 to "MANUAL_POST_PROCESSING",
            3 to "RAW",
            4 to "PRIVATE_REPROCESSING",
            5 to "READ_SENSOR_SETTINGS",
            6 to "BURST_CAPTURE",
            7 to "YUV_REPROCESSING",
            8 to "DEPTH_OUTPUT",
            9 to "CONSTRAINED_HIGH_SPEED_VIDEO",
            10 to "MOTION_TRACKING",
            11 to "LOGICAL_MULTI_CAMERA",
            12 to "MONOCHROME",
            13 to "SECURE_IMAGE_DATA",
            14 to "SYSTEM_CAMERA",
            15 to "OFFLINE_PROCESSING",
            16 to "ULTRA_HIGH_RESOLUTION_SENSOR",
            17 to "REMOSAIC_REPROCESSING",
            18 to "DYNAMIC_RANGE_TEN_BIT",
            19 to "STREAM_USE_CASE",
            20 to "COLOR_SPACE_PROFILES",
        )

        val AE_MODES = mapOf(
            0 to "OFF",
            1 to "ON",
            2 to "ON_AUTO_FLASH",
            3 to "ON_ALWAYS_FLASH",
            4 to "ON_AUTO_FLASH_REDEYE",
            5 to "ON_EXTERNAL_FLASH",
        )

        val AF_MODES = mapOf(
            0 to "OFF",
            1 to "AUTO",
            2 to "MACRO",
            3 to "CONTINUOUS_VIDEO",
            4 to "CONTINUOUS_PICTURE",
            5 to "EDOF",
        )

        val AWB_MODES = mapOf(
            0 to "OFF",
            1 to "AUTO",
            2 to "INCANDESCENT",
            3 to "FLUORESCENT",
            4 to "WARM_FLUORESCENT",
            5 to "DAYLIGHT",
            6 to "CLOUDY_DAYLIGHT",
            7 to "TWILIGHT",
            8 to "SHADE",
        )

        val ANTIBANDING_MODES = mapOf(0 to "OFF", 1 to "50HZ", 2 to "60HZ", 3 to "AUTO")
        val VIDEO_STABILIZATION_MODES = mapOf(0 to "OFF", 1 to "ON", 2 to "PREVIEW_STABILIZATION")
        val OPTICAL_STABILIZATION_MODES = mapOf(0 to "OFF", 1 to "ON")
        val NOISE_REDUCTION_MODES = mapOf(
            0 to "OFF",
            1 to "FAST",
            2 to "HIGH_QUALITY",
            3 to "MINIMAL",
            4 to "ZERO_SHUTTER_LAG",
        )
        val EDGE_MODES = mapOf(0 to "OFF", 1 to "FAST", 2 to "HIGH_QUALITY", 3 to "ZERO_SHUTTER_LAG")

        fun Map<Int, String>.nameOf(value: Int?): String =
            if (value == null) "NOT_REPORTED" else this[value] ?: "UNKNOWN($value)"

        fun IntArray?.names(table: Map<Int, String>): List<String> = this?.map { table.nameOf(it) }.orEmpty()
    }
}
