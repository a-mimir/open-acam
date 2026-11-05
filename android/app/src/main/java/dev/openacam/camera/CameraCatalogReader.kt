package dev.openacam.camera

import android.content.Context
import android.graphics.ImageFormat
import android.graphics.SurfaceTexture
import android.hardware.camera2.CameraCharacteristics
import android.hardware.camera2.CameraManager
import android.hardware.camera2.CameraMetadata
import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.media.MediaFormat
import android.util.Log
import android.util.Size

/** Builds the [CameraCatalog] from Camera2 and MediaCodec. */
class CameraCatalogReader(context: Context) {

    private val manager = context.getSystemService(CameraManager::class.java)

    fun read(): CameraCatalog {
        val encoder = findH264Encoder()
        val cameras = manager.cameraIdList.mapNotNull { id ->
            try {
                readCamera(id, manager.getCameraCharacteristics(id), encoder)
            } catch (e: Exception) {
                Log.w(TAG, "Skipping camera $id", e)
                null
            }
        }
        return CameraCatalog(
            cameras = cameras,
            h264EncoderName = encoder?.name,
            maxBitrate = encoder?.capabilities?.bitrateRange?.upper ?: DEFAULT_MAX_BITRATE,
        )
    }

    private fun readCamera(id: String, c: CameraCharacteristics, encoder: H264Encoder?): CameraInfo {
        val map = c.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP)
            ?: throw IllegalStateException("No stream configuration map")
        val fixedRates = c.get(CameraCharacteristics.CONTROL_AE_AVAILABLE_TARGET_FPS_RANGES).orEmpty()
            .filter { it.lower == it.upper }
            .map { it.upper }
        val encoderClass = MediaCodec::class.java
        val highSpeed = map.highSpeedVideoSizes.orEmpty().flatMap { size ->
            runCatching { map.getHighSpeedVideoFpsRangesFor(size).toList() }.getOrDefault(emptyList())
                .map { HighSpeedMode(size.toVideoSize(), FpsRange(it.lower, it.upper)) }
        }
        val modes = CameraModes.build(
            fixedRates = fixedRates,
            yuvMaxFps = maxFps(map.getOutputSizes(ImageFormat.YUV_420_888)) {
                map.getOutputMinFrameDuration(ImageFormat.YUV_420_888, it)
            },
            encoderMaxFps = maxFps(map.getOutputSizes(encoderClass)) {
                map.getOutputMinFrameDuration(encoderClass, it)
            },
            encoderSupports = { encoder?.capabilities?.isSizeSupported(it.width, it.height) == true },
            highSpeedModes = highSpeed,
        )
        val afModes = c.get(CameraCharacteristics.CONTROL_AF_AVAILABLE_MODES) ?: IntArray(0)
        val (controls, zoomMethod) = readControlCapabilities(c)
        return CameraInfo(
            id = id,
            facing = when (c.get(CameraCharacteristics.LENS_FACING)) {
                CameraMetadata.LENS_FACING_BACK -> "back"
                CameraMetadata.LENS_FACING_FRONT -> "front"
                CameraMetadata.LENS_FACING_EXTERNAL -> "external"
                else -> "unknown"
            },
            sensorOrientation = c.get(CameraCharacteristics.SENSOR_ORIENTATION) ?: 0,
            modes = modes,
            highSpeedModes = highSpeed,
            supportsContinuousVideoFocus = CameraMetadata.CONTROL_AF_MODE_CONTINUOUS_VIDEO in afModes,
            controls = controls,
            zoomMethod = zoomMethod,
            previewSizes = map.getOutputSizes(SurfaceTexture::class.java).orEmpty().map { it.toVideoSize() },
        )
    }

    private fun maxFps(sizes: Array<Size>?, minFrameDuration: (Size) -> Long) =
        sizes.orEmpty().associate { size ->
            val duration = minFrameDuration(size)
            size.toVideoSize() to if (duration > 0) 1e9 / duration else 0.0
        }

    private fun Size.toVideoSize() = VideoSize(width, height)

    private class H264Encoder(val name: String, val capabilities: MediaCodecInfo.VideoCapabilities)

    /** Prefers a hardware encoder; software H.264 cannot keep up with 1080p. */
    private fun findH264Encoder(): H264Encoder? =
        MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos
            .filter { info -> info.isEncoder && info.supportedTypes.any { it.equals(MediaFormat.MIMETYPE_VIDEO_AVC, ignoreCase = true) } }
            .sortedByDescending { it.isHardwareAccelerated }
            .firstNotNullOfOrNull { info ->
                info.getCapabilitiesForType(MediaFormat.MIMETYPE_VIDEO_AVC).videoCapabilities?.let { H264Encoder(info.name, it) }
            }

    private companion object {
        const val TAG = "CameraCatalogReader"
        const val DEFAULT_MAX_BITRATE = 20_000_000
    }
}
