package dev.openacam.camera

import org.json.JSONArray
import org.json.JSONObject

// Camera controls of docs/protocol.md "Camera controls". Plain Kotlin so the clamping logic is unit tested;
// ControlRequests.kt maps them to Camera2.

enum class AwbPreset(val wireName: String) {
    AUTO("auto"),
    INCANDESCENT("incandescent"),
    FLUORESCENT("fluorescent"),
    WARM_FLUORESCENT("warm-fluorescent"),
    DAYLIGHT("daylight"),
    CLOUDY_DAYLIGHT("cloudy-daylight"),
    TWILIGHT("twilight"),
    SHADE("shade"),
}

enum class Antibanding(val wireName: String) {
    AUTO("auto"),
    HZ_50("50hz"),
    HZ_60("60hz"),
    OFF("off"),
}

enum class ControlMode(val wireName: String) {
    AUTO("auto"),
    MANUAL("manual"),
}

/** What a camera, or a stream on it, lets the PC change. Empty, null or false means unavailable. */
data class ControlCapabilities(
    /** Exposure compensation range in steps of [exposureCompensationStep] EV. */
    val exposureCompensation: IntRange? = null,
    val exposureCompensationStep: Double = 0.0,
    val aeLock: Boolean = false,
    val iso: IntRange? = null,
    val exposureTimeNs: LongRange? = null,
    val awbPresets: List<AwbPreset> = emptyList(),
    val awbLock: Boolean = false,
    /** Closest focus distance in diopters; null for fixed-focus lenses or without manual focus. */
    val maxFocusDistance: Float? = null,
    val minZoom: Float = 1f,
    val maxZoom: Float = 1f,
    val torch: Boolean = false,
    val antibanding: List<Antibanding> = emptyList(),
    val stabilization: Boolean = false,
) {
    val manualExposure: Boolean get() = iso != null && exposureTimeNs != null

    /**
     * Narrows the camera's controls to what a stream honors. Constrained high-speed sessions override most
     * controls; only AE compensation, the 3A locks and zoom stay usable. Manual exposure is capped to one
     * frame duration, so it never lowers the frame rate.
     */
    fun forStream(kind: SessionKind, fps: Int): ControlCapabilities {
        if (kind == SessionKind.HIGH_SPEED) {
            return ControlCapabilities(
                exposureCompensation = exposureCompensation,
                exposureCompensationStep = exposureCompensationStep,
                aeLock = aeLock,
                awbLock = awbLock,
                minZoom = minZoom,
                maxZoom = maxZoom,
            )
        }
        val frameNs = 1_000_000_000L / fps.coerceAtLeast(1)
        val exposure = exposureTimeNs?.let { range ->
            if (range.first > frameNs) null else range.first..minOf(range.last, frameNs)
        }
        return copy(exposureTimeNs = exposure, iso = iso.takeIf { exposure != null })
    }

    fun toJson(): JSONObject {
        val json = JSONObject()
        exposureCompensation?.let {
            json.put("exposureCompensation", JSONObject().put("min", it.first).put("max", it.last).put("step", exposureCompensationStep))
        }
        if (aeLock) json.put("aeLock", true)
        if (iso != null && exposureTimeNs != null) {
            json.put(
                "manualExposure",
                JSONObject()
                    .put("isoMin", iso.first)
                    .put("isoMax", iso.last)
                    .put("exposureTimeMinNs", exposureTimeNs.first)
                    .put("exposureTimeMaxNs", exposureTimeNs.last),
            )
        }
        if (awbPresets.isNotEmpty()) json.put("awbModes", JSONArray(awbPresets.map { it.wireName }))
        if (awbLock) json.put("awbLock", true)
        maxFocusDistance?.let { json.put("focusDistance", JSONObject().put("max", it.toDouble())) }
        if (maxZoom > minZoom) json.put("zoom", JSONObject().put("min", minZoom.toDouble()).put("max", maxZoom.toDouble()))
        if (torch) json.put("torch", true)
        if (antibanding.isNotEmpty()) json.put("antibandingModes", JSONArray(antibanding.map { it.wireName }))
        if (stabilization) json.put("stabilization", true)
        return json
    }
}

/** What the camera reported for the latest frame: the choices of auto exposure and autofocus. */
data class MeasuredValues(val iso: Int?, val exposureTimeNs: Long?, val focusDistance: Float?) {
    fun toJson(): JSONObject = JSONObject().apply {
        iso?.let { put("iso", it) }
        exposureTimeNs?.let { put("exposureTimeNs", it) }
        focusDistance?.let { put("focusDistance", it.toDouble()) }
    }
}

/** The control values of a stream. A new stream starts from these defaults. */
data class CameraControls(
    val exposureCompensation: Int = 0,
    val aeLock: Boolean = false,
    val exposureMode: ControlMode = ControlMode.AUTO,
    val iso: Int? = null,
    val exposureTimeNs: Long? = null,
    val awbMode: AwbPreset = AwbPreset.AUTO,
    val awbLock: Boolean = false,
    val focusMode: ControlMode = ControlMode.AUTO,
    val focusDistance: Float? = null,
    val zoom: Float = 1f,
    val torch: Boolean = false,
    val antibanding: Antibanding = Antibanding.AUTO,
    val stabilization: Boolean = false,
) {
    /**
     * Applies the fields present in [json] (a SET_CONTROLS payload or START_STREAM `controls`), clamped to
     * [available]; unavailable or unknown values are ignored. Switching to manual exposure or focus without
     * explicit values starts from [measured], so the image does not jump.
     */
    fun update(json: JSONObject, available: ControlCapabilities, measured: MeasuredValues?): CameraControls {
        var result = this
        available.exposureCompensation?.let { range ->
            json.optIntOrNull("exposureCompensation")?.let { result = result.copy(exposureCompensation = it.coerceIn(range)) }
        }
        if (available.aeLock) json.optBooleanOrNull("aeLock")?.let { result = result.copy(aeLock = it) }

        val isoRange = available.iso
        val exposureRange = available.exposureTimeNs
        if (isoRange != null && exposureRange != null) {
            val mode = json.optEnum("exposureMode", ControlMode.entries) { it.wireName } ?: result.exposureMode
            val fromMeasured = mode == ControlMode.MANUAL && result.exposureMode == ControlMode.AUTO
            val iso = json.optIntOrNull("iso")
                ?: (if (fromMeasured) measured?.iso else null) ?: result.iso ?: measured?.iso ?: DEFAULT_ISO
            val time = json.optLongOrNull("exposureTimeNs")
                ?: (if (fromMeasured) measured?.exposureTimeNs else null) ?: result.exposureTimeNs ?: measured?.exposureTimeNs
                ?: exposureRange.last
            result = result.copy(exposureMode = mode)
            if (mode == ControlMode.MANUAL || json.has("iso") || json.has("exposureTimeNs")) {
                result = result.copy(iso = iso.coerceIn(isoRange), exposureTimeNs = time.coerceIn(exposureRange))
            }
        } else {
            result = result.copy(exposureMode = ControlMode.AUTO)
        }

        json.optEnum("awbMode", AwbPreset.entries) { it.wireName }?.let {
            if (it == AwbPreset.AUTO || it in available.awbPresets) result = result.copy(awbMode = it)
        }
        if (available.awbPresets.isEmpty()) result = result.copy(awbMode = AwbPreset.AUTO)
        if (available.awbLock) json.optBooleanOrNull("awbLock")?.let { result = result.copy(awbLock = it) }

        val maxFocus = available.maxFocusDistance
        if (maxFocus != null) {
            val mode = json.optEnum("focusMode", ControlMode.entries) { it.wireName } ?: result.focusMode
            val fromMeasured = mode == ControlMode.MANUAL && result.focusMode == ControlMode.AUTO
            val distance = json.optDoubleOrNull("focusDistance")?.toFloat()
                ?: (if (fromMeasured) measured?.focusDistance else null) ?: result.focusDistance ?: measured?.focusDistance ?: 0f
            result = result.copy(focusMode = mode)
            if (mode == ControlMode.MANUAL || json.has("focusDistance")) {
                result = result.copy(focusDistance = distance.coerceIn(0f, maxFocus))
            }
        } else {
            result = result.copy(focusMode = ControlMode.AUTO)
        }

        val zoom = json.optDoubleOrNull("zoom")?.toFloat() ?: result.zoom
        result = result.copy(zoom = zoom.coerceIn(available.minZoom, maxOf(available.minZoom, available.maxZoom)))
        result = result.copy(torch = available.torch && (json.optBooleanOrNull("torch") ?: result.torch))
        json.optEnum("antibanding", Antibanding.entries) { it.wireName }?.let {
            if (it in available.antibanding) result = result.copy(antibanding = it)
        }
        result = result.copy(stabilization = available.stabilization && (json.optBooleanOrNull("stabilization") ?: result.stabilization))
        return result
    }

    fun toJson(): JSONObject = JSONObject()
        .put("exposureCompensation", exposureCompensation)
        .put("aeLock", aeLock)
        .put("exposureMode", exposureMode.wireName)
        .apply {
            iso?.let { put("iso", it) }
            exposureTimeNs?.let { put("exposureTimeNs", it) }
        }
        .put("awbMode", awbMode.wireName)
        .put("awbLock", awbLock)
        .put("focusMode", focusMode.wireName)
        .apply { focusDistance?.let { put("focusDistance", it.toDouble()) } }
        .put("zoom", zoom.toDouble())
        .put("torch", torch)
        .put("antibanding", antibanding.wireName)
        .put("stabilization", stabilization)

    private companion object {
        const val DEFAULT_ISO = 100
    }
}

private fun JSONObject.optIntOrNull(name: String): Int? = if (has(name) && !isNull(name)) optInt(name) else null

private fun JSONObject.optLongOrNull(name: String): Long? = if (has(name) && !isNull(name)) optLong(name) else null

private fun JSONObject.optDoubleOrNull(name: String): Double? =
    if (has(name) && !isNull(name)) optDouble(name).takeUnless { it.isNaN() } else null

private fun JSONObject.optBooleanOrNull(name: String): Boolean? = if (has(name) && !isNull(name)) optBoolean(name) else null

private fun <T> JSONObject.optEnum(name: String, values: List<T>, wireName: (T) -> String): T? {
    val text = optString(name).ifEmpty { return null }
    return values.firstOrNull { wireName(it) == text }
}
