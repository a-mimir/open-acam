package dev.openacam.encoder

import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaCodecInfo.CodecProfileLevel
import android.media.MediaFormat
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.util.Log
import android.view.Surface
import dev.openacam.protocol.EncodedFrame
import dev.openacam.protocol.FrameFlags

class H264Settings(
    val width: Int,
    val height: Int,
    val fps: Int,
    val bitrate: Int,
    val keyframeIntervalMs: Int,
    /** Rate frames arrive at from the camera; higher than [fps] in high-speed sessions. */
    val inputFps: Int,
)

/**
 * Hardware H.264 encoder fed by a camera surface. Output is Annex-B, with SPS/PPS before every
 * keyframe so the PC can start decoding at any of them. Many encoders (HiSilicon included) do not
 * implement KEY_PREPEND_HEADER_TO_SYNC_FRAMES, so the codec config is prepended here instead.
 */
class H264Encoder(
    encoderName: String,
    private val settings: H264Settings,
    private val sink: (EncodedFrame) -> Unit,
    private val onError: (String) -> Unit,
) {
    private val codec = MediaCodec.createByCodecName(encoderName)
    @Volatile private var running = false
    private var codecConfig: ByteArray? = null

    lateinit var inputSurface: Surface
        private set

    private val callback = object : MediaCodec.Callback() {
        override fun onInputBufferAvailable(codec: MediaCodec, index: Int) = Unit

        override fun onOutputBufferAvailable(codec: MediaCodec, index: Int, info: MediaCodec.BufferInfo) {
            if (!running) return
            try {
                val buffer = codec.getOutputBuffer(index)
                if (buffer != null && info.size > 0 && info.flags and MediaCodec.BUFFER_FLAG_END_OF_STREAM == 0) {
                    var data = ByteArray(info.size)
                    buffer.position(info.offset)
                    buffer.get(data)
                    var flags = 0
                    if (info.flags and MediaCodec.BUFFER_FLAG_CODEC_CONFIG != 0) {
                        flags = flags or FrameFlags.CODEC_CONFIG
                        codecConfig = data
                    }
                    if (info.flags and MediaCodec.BUFFER_FLAG_KEY_FRAME != 0) {
                        flags = flags or FrameFlags.KEYFRAME
                        val config = codecConfig
                        if (config != null && !AnnexB.startsWithSps(data)) data = config + data
                    }
                    sink(EncodedFrame(info.presentationTimeUs, flags, data))
                }
                codec.releaseOutputBuffer(index, false)
            } catch (e: IllegalStateException) {
                // The codec was stopped while this buffer was being handled.
            }
        }

        override fun onError(codec: MediaCodec, e: MediaCodec.CodecException) {
            if (running) onError("H.264 encoder error: ${e.diagnosticInfo}")
        }

        override fun onOutputFormatChanged(codec: MediaCodec, format: MediaFormat) = Unit
    }

    /** Configures and starts the encoder; [inputSurface] is valid afterwards. Callbacks run on [handler]. */
    fun start(handler: Handler) {
        codec.setCallback(callback, handler)
        try {
            codec.configure(format(tuned = true), null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
        } catch (e: Exception) {
            // Some encoders reject the profile, level or latency hints: retry with the essentials only.
            Log.w(TAG, "Encoder rejected the tuned format, retrying with a basic one", e)
            codec.reset()
            codec.setCallback(callback, handler)
            codec.configure(format(tuned = false), null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
        }
        inputSurface = codec.createInputSurface()
        running = true
        codec.start()
    }

    fun requestKeyframe() {
        if (!running) return
        runCatching {
            codec.setParameters(Bundle().apply { putInt(MediaCodec.PARAMETER_KEY_REQUEST_SYNC_FRAME, 0) })
        }
    }

    fun stop() {
        running = false
        runCatching { codec.stop() }
        codec.release()
        if (::inputSurface.isInitialized) inputSurface.release()
    }

    private fun format(tuned: Boolean): MediaFormat =
        MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_AVC, settings.width, settings.height).apply {
            setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface)
            setInteger(MediaFormat.KEY_BIT_RATE, settings.bitrate)
            setInteger(MediaFormat.KEY_BITRATE_MODE, MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_VBR)
            setInteger(MediaFormat.KEY_FRAME_RATE, settings.fps)
            setFloat(MediaFormat.KEY_I_FRAME_INTERVAL, settings.keyframeIntervalMs / 1000f)
            if (settings.inputFps > settings.fps) {
                setFloat(MediaFormat.KEY_MAX_FPS_TO_ENCODER, settings.fps.toFloat())
            }
            if (tuned) {
                setInteger(MediaFormat.KEY_PRIORITY, 0)
                setInteger(MediaFormat.KEY_OPERATING_RATE, settings.inputFps)
                setInteger(MediaFormat.KEY_MAX_B_FRAMES, 0)
                setInteger(MediaFormat.KEY_PROFILE, CodecProfileLevel.AVCProfileHigh)
                setInteger(MediaFormat.KEY_LEVEL, CodecProfileLevel.AVCLevel41)
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) setInteger(MediaFormat.KEY_LATENCY, 1)
            }
        }

    private companion object {
        const val TAG = "H264Encoder"
    }
}
