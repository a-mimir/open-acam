package dev.openacam.camera

import android.graphics.Rect
import android.hardware.camera2.CameraCharacteristics
import android.hardware.camera2.CameraMetadata
import android.hardware.camera2.CaptureRequest
import android.hardware.camera2.CaptureResult
import android.os.Build

// Maps CameraControls.kt to Camera2: what a camera offers, and how a capture request applies the values.

/** How the camera zooms: CONTROL_ZOOM_RATIO (Android 11+, when reported) or a crop of the active array. */
data class ZoomMethod(val useZoomRatio: Boolean = false, val activeWidth: Int = 0, val activeHeight: Int = 0)

fun readControlCapabilities(c: CameraCharacteristics): Pair<ControlCapabilities, ZoomMethod> {
    val aeModes = c.get(CameraCharacteristics.CONTROL_AE_AVAILABLE_MODES) ?: IntArray(0)
    val afModes = c.get(CameraCharacteristics.CONTROL_AF_AVAILABLE_MODES) ?: IntArray(0)
    val awbModes = c.get(CameraCharacteristics.CONTROL_AWB_AVAILABLE_MODES) ?: IntArray(0)
    val antibandingModes = c.get(CameraCharacteristics.CONTROL_AE_AVAILABLE_ANTIBANDING_MODES) ?: IntArray(0)
    val stabilizationModes = c.get(CameraCharacteristics.CONTROL_AVAILABLE_VIDEO_STABILIZATION_MODES) ?: IntArray(0)
    val compensation = c.get(CameraCharacteristics.CONTROL_AE_COMPENSATION_RANGE)?.takeIf { it.upper > it.lower }
    val compensationStep = c.get(CameraCharacteristics.CONTROL_AE_COMPENSATION_STEP)?.toDouble() ?: 0.0
    val isoRange = c.get(CameraCharacteristics.SENSOR_INFO_SENSITIVITY_RANGE)
    val exposureRange = c.get(CameraCharacteristics.SENSOR_INFO_EXPOSURE_TIME_RANGE)
    // Many LIMITED devices (the reference phone included) accept AE_MODE_OFF without declaring MANUAL_SENSOR.
    val manualExposure = CameraMetadata.CONTROL_AE_MODE_OFF in aeModes && isoRange != null && exposureRange != null
    val minFocus = c.get(CameraCharacteristics.LENS_INFO_MINIMUM_FOCUS_DISTANCE) ?: 0f

    val zoomRatioRange = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
        c.get(CameraCharacteristics.CONTROL_ZOOM_RATIO_RANGE)
    } else {
        null
    }
    val maxDigitalZoom = c.get(CameraCharacteristics.SCALER_AVAILABLE_MAX_DIGITAL_ZOOM) ?: 1f
    val activeArray = c.get(CameraCharacteristics.SENSOR_INFO_ACTIVE_ARRAY_SIZE)

    val capabilities = ControlCapabilities(
        exposureCompensation = compensation?.let { it.lower..it.upper },
        exposureCompensationStep = compensationStep,
        aeLock = c.get(CameraCharacteristics.CONTROL_AE_LOCK_AVAILABLE) == true,
        iso = if (manualExposure) isoRange!!.lower..isoRange.upper else null,
        exposureTimeNs = if (manualExposure) exposureRange!!.lower..exposureRange.upper else null,
        awbPresets = AwbPreset.entries.filter { awbConstant(it) in awbModes },
        awbLock = c.get(CameraCharacteristics.CONTROL_AWB_LOCK_AVAILABLE) == true,
        maxFocusDistance = minFocus.takeIf { it > 0f && CameraMetadata.CONTROL_AF_MODE_OFF in afModes },
        minZoom = zoomRatioRange?.lower ?: 1f,
        maxZoom = zoomRatioRange?.upper ?: if (activeArray != null) maxDigitalZoom else 1f,
        torch = c.get(CameraCharacteristics.FLASH_INFO_AVAILABLE) == true,
        antibanding = Antibanding.entries.filter { antibandingConstant(it) in antibandingModes },
        stabilization = CameraMetadata.CONTROL_VIDEO_STABILIZATION_MODE_ON in stabilizationModes,
    )
    val zoom = ZoomMethod(zoomRatioRange != null, activeArray?.width() ?: 0, activeArray?.height() ?: 0)
    return capabilities to zoom
}

/**
 * Sets [controls] on a repeating request. [available] is the stream's capabilities
 * ([ControlCapabilities.forStream]): high-speed sessions only get the controls they honor.
 */
fun CaptureRequest.Builder.applyControls(
    controls: CameraControls,
    available: ControlCapabilities,
    camera: CameraInfo,
    plan: StreamPlan,
) {
    val manualExposure = available.manualExposure && controls.exposureMode == ControlMode.MANUAL &&
        controls.iso != null && controls.exposureTimeNs != null
    if (manualExposure) {
        set(CaptureRequest.CONTROL_AE_MODE, CameraMetadata.CONTROL_AE_MODE_OFF)
        set(CaptureRequest.SENSOR_SENSITIVITY, controls.iso)
        set(CaptureRequest.SENSOR_EXPOSURE_TIME, controls.exposureTimeNs)
        set(CaptureRequest.SENSOR_FRAME_DURATION, 1_000_000_000L / plan.config.fps)
    } else {
        if (plan.sessionKind == SessionKind.REGULAR) set(CaptureRequest.CONTROL_AE_MODE, CameraMetadata.CONTROL_AE_MODE_ON)
        if (available.exposureCompensation != null) set(CaptureRequest.CONTROL_AE_EXPOSURE_COMPENSATION, controls.exposureCompensation)
        if (available.aeLock) set(CaptureRequest.CONTROL_AE_LOCK, controls.aeLock)
    }
    if (controls.antibanding in available.antibanding) {
        set(CaptureRequest.CONTROL_AE_ANTIBANDING_MODE, antibandingConstant(controls.antibanding))
    }

    if (available.awbPresets.isNotEmpty()) set(CaptureRequest.CONTROL_AWB_MODE, awbConstant(controls.awbMode))
    if (available.awbLock) set(CaptureRequest.CONTROL_AWB_LOCK, controls.awbLock)

    if (plan.sessionKind == SessionKind.REGULAR) {
        val focus = controls.focusDistance
        if (available.maxFocusDistance != null && controls.focusMode == ControlMode.MANUAL && focus != null) {
            set(CaptureRequest.CONTROL_AF_MODE, CameraMetadata.CONTROL_AF_MODE_OFF)
            set(CaptureRequest.LENS_FOCUS_DISTANCE, focus)
        } else if (camera.supportsContinuousVideoFocus) {
            set(CaptureRequest.CONTROL_AF_MODE, CameraMetadata.CONTROL_AF_MODE_CONTINUOUS_VIDEO)
        }
    }

    if (available.maxZoom > available.minZoom) applyZoom(controls.zoom, camera.zoomMethod)

    if (available.torch) {
        set(CaptureRequest.FLASH_MODE, if (controls.torch) CameraMetadata.FLASH_MODE_TORCH else CameraMetadata.FLASH_MODE_OFF)
    }
    if (available.stabilization) {
        set(
            CaptureRequest.CONTROL_VIDEO_STABILIZATION_MODE,
            if (controls.stabilization) {
                CameraMetadata.CONTROL_VIDEO_STABILIZATION_MODE_ON
            } else {
                CameraMetadata.CONTROL_VIDEO_STABILIZATION_MODE_OFF
            },
        )
    }
}

private fun CaptureRequest.Builder.applyZoom(zoom: Float, method: ZoomMethod) {
    if (method.useZoomRatio && Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
        set(CaptureRequest.CONTROL_ZOOM_RATIO, zoom)
        return
    }
    if (method.activeWidth <= 0 || method.activeHeight <= 0) return
    // The crop region is relative to the active array; the camera fits the output aspect ratio inside it.
    val width = (method.activeWidth / zoom).toInt()
    val height = (method.activeHeight / zoom).toInt()
    val left = (method.activeWidth - width) / 2
    val top = (method.activeHeight - height) / 2
    set(CaptureRequest.SCALER_CROP_REGION, Rect(left, top, left + width, top + height))
}

fun CaptureResult.toMeasuredValues() = MeasuredValues(
    iso = get(CaptureResult.SENSOR_SENSITIVITY),
    exposureTimeNs = get(CaptureResult.SENSOR_EXPOSURE_TIME),
    focusDistance = get(CaptureResult.LENS_FOCUS_DISTANCE),
)

private fun awbConstant(preset: AwbPreset): Int = when (preset) {
    AwbPreset.AUTO -> CameraMetadata.CONTROL_AWB_MODE_AUTO
    AwbPreset.INCANDESCENT -> CameraMetadata.CONTROL_AWB_MODE_INCANDESCENT
    AwbPreset.FLUORESCENT -> CameraMetadata.CONTROL_AWB_MODE_FLUORESCENT
    AwbPreset.WARM_FLUORESCENT -> CameraMetadata.CONTROL_AWB_MODE_WARM_FLUORESCENT
    AwbPreset.DAYLIGHT -> CameraMetadata.CONTROL_AWB_MODE_DAYLIGHT
    AwbPreset.CLOUDY_DAYLIGHT -> CameraMetadata.CONTROL_AWB_MODE_CLOUDY_DAYLIGHT
    AwbPreset.TWILIGHT -> CameraMetadata.CONTROL_AWB_MODE_TWILIGHT
    AwbPreset.SHADE -> CameraMetadata.CONTROL_AWB_MODE_SHADE
}

private fun antibandingConstant(mode: Antibanding): Int = when (mode) {
    Antibanding.AUTO -> CameraMetadata.CONTROL_AE_ANTIBANDING_MODE_AUTO
    Antibanding.HZ_50 -> CameraMetadata.CONTROL_AE_ANTIBANDING_MODE_50HZ
    Antibanding.HZ_60 -> CameraMetadata.CONTROL_AE_ANTIBANDING_MODE_60HZ
    Antibanding.OFF -> CameraMetadata.CONTROL_AE_ANTIBANDING_MODE_OFF
}
