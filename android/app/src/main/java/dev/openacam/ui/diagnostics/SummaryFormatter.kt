package dev.openacam.ui.diagnostics

import android.content.Context
import androidx.annotation.StringRes
import dev.openacam.R
import dev.openacam.diagnostics.CameraFacing
import dev.openacam.diagnostics.CodecInspector
import dev.openacam.diagnostics.DiagnosticsResult
import dev.openacam.diagnostics.ProbeSpec

/** Builds the localized, human-friendly summary shown above the technical report. */
class SummaryFormatter(private val context: Context) {

    fun format(result: DiagnosticsResult): String = buildString {
        val device = result.device
        appendLine(
            context.getString(R.string.summary_device, device.manufacturer, device.model, device.androidRelease, device.sdkInt),
        )

        for (camera in result.cameras) {
            appendLine()
            appendLine(context.getString(R.string.summary_camera_header, camera.id, facingName(camera.facing)))
            if (!camera.listed) bullet(R.string.summary_camera_hidden)
            bullet(R.string.summary_hw_level, camera.hardwareLevel)
            bullet(R.string.summary_manual_sensor, yesNo(camera.hasManualSensor))
            bullet(R.string.summary_manual_focus, yesNo(camera.hasManualFocus))
            bullet(R.string.summary_fps_ranges, camera.aeTargetFpsRanges.joinToString { "${it.lower}-${it.upper}" })
            bullet(R.string.summary_declares_720p60, yesNo(camera.declares(1280, 720, 60)))
            bullet(R.string.summary_declares_1080p30, yesNo(camera.declares(1920, 1080, 30)))
            bullet(
                R.string.summary_high_speed,
                camera.highSpeedVideo.joinToString().ifEmpty { context.getString(R.string.none) },
            )

            val probes = result.probes
            if (probes == null) {
                bullet(R.string.summary_not_measured)
            } else {
                probes.filter { it.spec.cameraId == camera.id }.forEach { probe ->
                    val fps = probe.measuredFps
                    if (fps != null) {
                        bullet(R.string.summary_measured, label(probe.spec), fps)
                    } else {
                        bullet(R.string.summary_measured_failed, label(probe.spec), probe.error.orEmpty())
                    }
                }
            }
        }

        appendLine()
        appendLine(context.getString(R.string.summary_encoders_header))
        for ((mimeType, codecName) in SUMMARY_CODECS) {
            val encoders = result.encoders.filter { it.mimeType.equals(mimeType, ignoreCase = true) }
            if (encoders.isEmpty()) bullet(R.string.summary_encoder_none, codecName)
            encoders.forEach { bullet(R.string.summary_encoder_line, codecName, it.name, yesNo(it.hardwareAccelerated)) }
        }
    }.trimEnd()

    /** Localized version of [ProbeSpec.label]. */
    fun label(spec: ProbeSpec): String = buildString {
        append(
            context.getString(
                R.string.probe_label,
                spec.formatName,
                spec.width,
                spec.height,
                spec.fpsRange.lower,
                spec.fpsRange.upper,
            ),
        )
        if (spec.highSpeed) append(context.getString(R.string.probe_label_high_speed))
        spec.encoderFpsCap?.let { append(context.getString(R.string.probe_label_capped, it)) }
    }

    private fun StringBuilder.bullet(@StringRes resId: Int, vararg args: Any) {
        append("• ")
        appendLine(context.getString(resId, *args))
    }

    private fun yesNo(value: Boolean): String = context.getString(if (value) R.string.yes else R.string.no)

    private fun facingName(facing: CameraFacing): String = context.getString(
        when (facing) {
            CameraFacing.BACK -> R.string.facing_back
            CameraFacing.FRONT -> R.string.facing_front
            CameraFacing.EXTERNAL -> R.string.facing_external
            CameraFacing.UNKNOWN -> R.string.facing_unknown
        },
    )

    private companion object {
        val SUMMARY_CODECS = listOf(CodecInspector.MIME_H264 to "H.264", CodecInspector.MIME_H265 to "H.265")
    }
}
