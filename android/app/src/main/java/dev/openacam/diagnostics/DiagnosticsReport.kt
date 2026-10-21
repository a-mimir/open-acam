package dev.openacam.diagnostics

import java.time.Instant
import java.util.Locale

data class DiagnosticsResult(
    val device: DeviceInfo,
    val cameras: List<CameraReport>,
    val encoders: List<EncoderReport>,
    /** Null until the real frame-rate probe has run. */
    val probes: List<ProbeResult>?,
    val generatedAtMs: Long,
)

/** Renders the technical report. It is always English: it is meant to be pasted into bug reports. */
object DiagnosticsReport {

    fun render(result: DiagnosticsResult): String = buildString {
        appendLine("OpenACam diagnostics report")
        field("App version", result.device.appVersion)
        field("Generated", Instant.ofEpochMilli(result.generatedAtMs))

        renderDevice(result.device)
        renderProbes(result.probes)
        result.cameras.forEach { renderCamera(it) }
        renderEncoders(result.encoders)
    }.trimEnd() + "\n"

    private fun StringBuilder.renderDevice(device: DeviceInfo) {
        section("Device")
        field("Manufacturer", device.manufacturer)
        field("Model", device.model)
        field("Device", device.device)
        field("Hardware", device.hardware)
        device.socModel?.let { field("SoC", it) }
        field("Android", "${device.androidRelease} (API ${device.sdkInt})")
        field("Build", device.buildDisplay)
    }

    private fun StringBuilder.renderProbes(probes: List<ProbeResult>?) {
        section("Measured frame rates")
        when {
            probes == null -> appendLine("not measured")
            probes.isEmpty() -> appendLine("no camera could be measured")
            else -> probes.forEach { probe ->
                val outcome = probe.measuredFps?.let { "${decimal(it)} fps" } ?: "failed: ${probe.error}"
                appendLine("camera ${probe.spec.cameraId} ${probe.spec.label}: $outcome")
            }
        }
    }

    private fun StringBuilder.renderCamera(camera: CameraReport) {
        val visibility = if (camera.listed) "listed" else "hidden"
        section("Camera ${camera.id} (${camera.facing.name.lowercase()}, $visibility)")
        field("Hardware level", camera.hardwareLevel)
        field("Capabilities", list(camera.capabilities))
        field("Sensor orientation", camera.sensorOrientation)
        field("Physical camera ids", list(camera.physicalCameraIds))
        field("Focal lengths (mm)", list(camera.focalLengthsMm.map { decimal(it.toDouble()) }))
        field("Apertures", list(camera.apertures.map { "f/${decimal(it.toDouble())}" }))
        field("Pixel array", camera.pixelArraySize)
        field("ISO range", camera.isoRange)
        field("Exposure time range", camera.exposureTimeRangeNs?.let { "${duration(it.lower)} - ${duration(it.upper)}" })
        field("Max frame duration", camera.maxFrameDurationNs?.let(::duration))
        field("AE target fps ranges", list(camera.aeTargetFpsRanges.map { "${it.lower}-${it.upper}" }))
        field("AE modes", list(camera.aeModes))
        field("AF modes", list(camera.afModes))
        field("AWB modes", list(camera.awbModes))
        field("Anti-banding modes", list(camera.antibandingModes))
        field("Video stabilization", list(camera.videoStabilizationModes))
        field("Optical stabilization", list(camera.opticalStabilizationModes))
        field("Noise reduction", list(camera.noiseReductionModes))
        field("Edge modes", list(camera.edgeModes))
        field("Exposure compensation", camera.aeCompensationRange?.let { "$it step ${camera.aeCompensationStep}" })
        field("Max regions AE/AF/AWB", "${camera.maxRegionsAe}/${camera.maxRegionsAf}/${camera.maxRegionsAwb}")
        field("Min focus distance (diopters)", camera.minFocusDistance?.let { decimal(it.toDouble()) })
        field("Max digital zoom", camera.maxDigitalZoom?.let { "${decimal(it.toDouble())}x" })
        field("Zoom ratio range", camera.zoomRatioRange)
        field("Flash", if (camera.flashAvailable) "yes" else "no")
        field("High-speed video", list(camera.highSpeedVideo))

        for ((format, sizes) in camera.outputs) {
            appendLine("Outputs ${format.label}:")
            if (sizes.isEmpty()) appendLine("  none")
            sizes.forEach { size ->
                val fps = size.maxFps?.let { "max ${decimal(it)} fps" } ?: "max fps not reported"
                val stall = if (size.stallDurationNs > 0) ", stall ${duration(size.stallDurationNs)}" else ""
                appendLine("  ${size.width}x${size.height}: $fps$stall")
            }
        }
    }

    private fun StringBuilder.renderEncoders(encoders: List<EncoderReport>) {
        section("Video encoders")
        if (encoders.isEmpty()) appendLine("none")
        encoders.forEach { encoder ->
            appendLine("${encoder.name} (${encoder.mimeType})")
            appendLine(
                "  hardware: ${yesNo(encoder.hardwareAccelerated)}, software only: ${yesNo(encoder.softwareOnly)}, " +
                    "vendor: ${yesNo(encoder.vendor)}, surface input: ${yesNo(encoder.surfaceInput)}",
            )
            appendLine("  width ${encoder.widthRange}, height ${encoder.heightRange}, fps ${encoder.frameRateRange}")
            appendLine("  bitrate ${encoder.bitrateRange} bps, modes: ${list(encoder.bitrateModes)}")
            appendLine("  profiles: ${list(encoder.profileLevels)}")
            appendLine("  max instances: ${encoder.maxInstances}")
            encoder.sizeChecks.forEach { check ->
                val achievable = check.achievableFps?.let {
                    ", achievable ${decimal(it.lower)}-${decimal(it.upper)} fps"
                } ?: ""
                appendLine("  ${check.width}x${check.height}@${check.fps}: ${if (check.supported) "supported" else "not supported"}$achievable")
            }
        }
    }

    private fun StringBuilder.section(title: String) {
        appendLine()
        appendLine("== $title ==")
    }

    private fun StringBuilder.field(name: String, value: Any?) {
        appendLine("$name: ${value ?: "not reported"}")
    }

    private fun list(values: List<Any>): String = if (values.isEmpty()) "none" else values.joinToString()

    private fun yesNo(value: Boolean): String = if (value) "yes" else "no"

    private fun decimal(value: Double): String = String.format(Locale.ROOT, "%.1f", value)

    private fun duration(ns: Long): String = when {
        ns < 1_000_000 -> String.format(Locale.ROOT, "%.1f us", ns / 1_000.0)
        else -> String.format(Locale.ROOT, "%.2f ms", ns / 1_000_000.0)
    }
}
