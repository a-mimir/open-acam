package dev.openacam.diagnostics

import android.media.MediaCodecInfo
import android.media.MediaCodecInfo.CodecProfileLevel
import android.media.MediaCodecList
import android.os.Build
import android.util.Range

data class SizeCheck(
    val width: Int,
    val height: Int,
    val fps: Int,
    val supported: Boolean,
    val achievableFps: Range<Double>?,
)

data class EncoderReport(
    val name: String,
    val mimeType: String,
    val hardwareAccelerated: Boolean,
    val softwareOnly: Boolean,
    val vendor: Boolean,
    val surfaceInput: Boolean,
    val widthRange: Range<Int>,
    val heightRange: Range<Int>,
    val bitrateRange: Range<Int>,
    val frameRateRange: Range<Int>,
    val bitrateModes: List<String>,
    val profileLevels: List<String>,
    val maxInstances: Int,
    val sizeChecks: List<SizeCheck>,
)

/** Lists the video encoders relevant for streaming (H.264, H.265 and any MJPEG/JPEG encoder). */
object CodecInspector {

    const val MIME_H264 = "video/avc"
    const val MIME_H265 = "video/hevc"

    private val SIZE_CHECKS = listOf(
        Triple(1280, 720, 30),
        Triple(1280, 720, 60),
        Triple(1920, 1080, 30),
        Triple(1920, 1080, 60),
    )

    fun inspect(): List<EncoderReport> =
        MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos
            .filter { it.isEncoder }
            .flatMap { info ->
                info.supportedTypes
                    .filter(::isRelevant)
                    .mapNotNull { type -> runCatching { report(info, type) }.getOrNull() }
            }

    private fun isRelevant(type: String): Boolean {
        val lower = type.lowercase()
        return lower == MIME_H264 || lower == MIME_H265 || "jpeg" in lower
    }

    private fun report(info: MediaCodecInfo, type: String): EncoderReport? {
        val caps = info.getCapabilitiesForType(type)
        val video = caps.videoCapabilities ?: return null
        return EncoderReport(
            name = info.name,
            mimeType = type,
            hardwareAccelerated = info.isHardwareAccelerated,
            softwareOnly = info.isSoftwareOnly,
            vendor = info.isVendor,
            surfaceInput = MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface in caps.colorFormats,
            widthRange = video.supportedWidths,
            heightRange = video.supportedHeights,
            bitrateRange = video.bitrateRange,
            frameRateRange = video.supportedFrameRates,
            bitrateModes = bitrateModes(caps.encoderCapabilities),
            profileLevels = caps.profileLevels.map { profileLevelName(type, it) }.distinct(),
            maxInstances = caps.maxSupportedInstances,
            sizeChecks = SIZE_CHECKS.map { (width, height, fps) ->
                SizeCheck(
                    width = width,
                    height = height,
                    fps = fps,
                    supported = video.areSizeAndRateSupported(width, height, fps.toDouble()),
                    achievableFps = runCatching { video.getAchievableFrameRatesFor(width, height) }.getOrNull(),
                )
            },
        )
    }

    private fun bitrateModes(encoder: MediaCodecInfo.EncoderCapabilities?): List<String> {
        if (encoder == null) return emptyList()
        val modes = mutableListOf(
            MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_CQ to "CQ",
            MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_VBR to "VBR",
            MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_CBR to "CBR",
        )
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            modes += MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_CBR_FD to "CBR_FD"
        }
        return modes.filter { encoder.isBitrateModeSupported(it.first) }.map { it.second }
    }

    private fun profileLevelName(type: String, pl: CodecProfileLevel): String {
        val (profiles, levels) = when (type.lowercase()) {
            MIME_H264 -> AVC_PROFILES to AVC_LEVELS
            MIME_H265 -> HEVC_PROFILES to HEVC_LEVELS
            else -> emptyMap<Int, String>() to emptyMap()
        }
        val profile = profiles[pl.profile] ?: "0x%x".format(pl.profile)
        val level = levels[pl.level] ?: "0x%x".format(pl.level)
        return "$profile/$level"
    }

    private val AVC_PROFILES = mapOf(
        CodecProfileLevel.AVCProfileBaseline to "Baseline",
        CodecProfileLevel.AVCProfileConstrainedBaseline to "ConstrainedBaseline",
        CodecProfileLevel.AVCProfileMain to "Main",
        CodecProfileLevel.AVCProfileExtended to "Extended",
        CodecProfileLevel.AVCProfileHigh to "High",
        CodecProfileLevel.AVCProfileConstrainedHigh to "ConstrainedHigh",
        CodecProfileLevel.AVCProfileHigh10 to "High10",
        CodecProfileLevel.AVCProfileHigh422 to "High422",
        CodecProfileLevel.AVCProfileHigh444 to "High444",
    )

    private val AVC_LEVELS = mapOf(
        CodecProfileLevel.AVCLevel1 to "1",
        CodecProfileLevel.AVCLevel1b to "1b",
        CodecProfileLevel.AVCLevel11 to "1.1",
        CodecProfileLevel.AVCLevel12 to "1.2",
        CodecProfileLevel.AVCLevel13 to "1.3",
        CodecProfileLevel.AVCLevel2 to "2",
        CodecProfileLevel.AVCLevel21 to "2.1",
        CodecProfileLevel.AVCLevel22 to "2.2",
        CodecProfileLevel.AVCLevel3 to "3",
        CodecProfileLevel.AVCLevel31 to "3.1",
        CodecProfileLevel.AVCLevel32 to "3.2",
        CodecProfileLevel.AVCLevel4 to "4",
        CodecProfileLevel.AVCLevel41 to "4.1",
        CodecProfileLevel.AVCLevel42 to "4.2",
        CodecProfileLevel.AVCLevel5 to "5",
        CodecProfileLevel.AVCLevel51 to "5.1",
        CodecProfileLevel.AVCLevel52 to "5.2",
        CodecProfileLevel.AVCLevel6 to "6",
        CodecProfileLevel.AVCLevel61 to "6.1",
        CodecProfileLevel.AVCLevel62 to "6.2",
    )

    private val HEVC_PROFILES = mapOf(
        CodecProfileLevel.HEVCProfileMain to "Main",
        CodecProfileLevel.HEVCProfileMain10 to "Main10",
        CodecProfileLevel.HEVCProfileMainStill to "MainStill",
        CodecProfileLevel.HEVCProfileMain10HDR10 to "Main10HDR10",
        CodecProfileLevel.HEVCProfileMain10HDR10Plus to "Main10HDR10Plus",
    )

    private val HEVC_LEVELS = mapOf(
        CodecProfileLevel.HEVCMainTierLevel1 to "Main1",
        CodecProfileLevel.HEVCHighTierLevel1 to "High1",
        CodecProfileLevel.HEVCMainTierLevel2 to "Main2",
        CodecProfileLevel.HEVCHighTierLevel2 to "High2",
        CodecProfileLevel.HEVCMainTierLevel21 to "Main2.1",
        CodecProfileLevel.HEVCHighTierLevel21 to "High2.1",
        CodecProfileLevel.HEVCMainTierLevel3 to "Main3",
        CodecProfileLevel.HEVCHighTierLevel3 to "High3",
        CodecProfileLevel.HEVCMainTierLevel31 to "Main3.1",
        CodecProfileLevel.HEVCHighTierLevel31 to "High3.1",
        CodecProfileLevel.HEVCMainTierLevel4 to "Main4",
        CodecProfileLevel.HEVCHighTierLevel4 to "High4",
        CodecProfileLevel.HEVCMainTierLevel41 to "Main4.1",
        CodecProfileLevel.HEVCHighTierLevel41 to "High4.1",
        CodecProfileLevel.HEVCMainTierLevel5 to "Main5",
        CodecProfileLevel.HEVCHighTierLevel5 to "High5",
        CodecProfileLevel.HEVCMainTierLevel51 to "Main5.1",
        CodecProfileLevel.HEVCHighTierLevel51 to "High5.1",
        CodecProfileLevel.HEVCMainTierLevel52 to "Main5.2",
        CodecProfileLevel.HEVCHighTierLevel52 to "High5.2",
        CodecProfileLevel.HEVCMainTierLevel6 to "Main6",
        CodecProfileLevel.HEVCHighTierLevel6 to "High6",
        CodecProfileLevel.HEVCMainTierLevel61 to "Main6.1",
        CodecProfileLevel.HEVCHighTierLevel61 to "High6.1",
        CodecProfileLevel.HEVCMainTierLevel62 to "Main6.2",
        CodecProfileLevel.HEVCHighTierLevel62 to "High6.2",
    )
}
