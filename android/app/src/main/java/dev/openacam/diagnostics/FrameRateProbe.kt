package dev.openacam.diagnostics

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.ImageFormat
import android.hardware.camera2.CameraCaptureSession
import android.hardware.camera2.CameraConstrainedHighSpeedCaptureSession
import android.hardware.camera2.CameraDevice
import android.hardware.camera2.CameraManager
import android.hardware.camera2.CaptureRequest
import android.hardware.camera2.params.OutputConfiguration
import android.hardware.camera2.params.SessionConfiguration
import android.media.ImageReader
import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaFormat
import android.os.Handler
import android.os.HandlerThread
import android.os.SystemClock
import android.util.Log
import android.util.Range
import android.view.Surface
import java.util.concurrent.Executor
import java.util.concurrent.atomic.AtomicInteger
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.delay
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull

data class ProbeSpec(
    val cameraId: String,
    /** [StreamFormat.ENCODER_SURFACE] means the camera feeds an H.264 encoder and encoded frames are counted. */
    val format: StreamFormat,
    val width: Int,
    val height: Int,
    val fpsRange: Range<Int>,
    val highSpeed: Boolean = false,
    /** Frame rate the encoder input is limited to (KEY_MAX_FPS_TO_ENCODER), or null for no limit. */
    val encoderFpsCap: Int? = null,
) {
    val formatName: String get() = if (format == StreamFormat.ENCODER_SURFACE) "H.264" else format.label

    /** English label for the technical report. */
    val label: String
        get() = buildString {
            append("$formatName ${width}x$height @ ${fpsRange.lower}-${fpsRange.upper}")
            if (highSpeed) append(" high-speed")
            encoderFpsCap?.let { append(" capped to $it") }
        }
}

data class ProbeResult(val spec: ProbeSpec, val measuredFps: Double?, val error: String?)

/**
 * Streams each camera for a few seconds and measures the frame rate it really delivers.
 * Declared capabilities are not enough: vendors often cap third-party apps below what they declare.
 * Each camera is opened once for all its tests, so a pop-up front camera only rises once.
 */
class FrameRateProbe(context: Context) {

    private val manager = context.getSystemService(CameraManager::class.java)

    /** Requires the CAMERA permission and a foreground activity. [onProgress] runs on the caller's dispatcher. */
    suspend fun run(cameras: List<CameraReport>, onProgress: (ProbeSpec) -> Unit): List<ProbeResult> {
        val thread = HandlerThread("FrameRateProbe").apply { start() }
        val handler = Handler(thread.looper)
        val results = mutableListOf<ProbeResult>()
        try {
            for (camera in cameras.sortedBy { !it.listed }) {
                val specs = plan(camera)
                if (specs.isEmpty()) continue
                onProgress(specs.first())
                val device = try {
                    openCamera(camera.id, handler)
                } catch (e: CancellationException) {
                    throw e
                } catch (e: Exception) {
                    specs.mapTo(results) { ProbeResult(it, null, describe(e)) }
                    continue
                }
                try {
                    for (spec in specs) {
                        onProgress(spec)
                        results += if (spec.format == StreamFormat.ENCODER_SURFACE) {
                            measureEncoder(device, spec, handler)
                        } else {
                            measureReader(device, spec, handler)
                        }
                    }
                } finally {
                    device.close()
                }
            }
        } finally {
            thread.quitSafely()
        }
        return results
    }

    private fun plan(camera: CameraReport): List<ProbeSpec> {
        val fps60 = pickRange(camera.aeTargetFpsRanges, 60)
        val fps30 = pickRange(camera.aeTargetFpsRanges, 30)
        val specs = mutableListOf<ProbeSpec>()
        fun add(format: StreamFormat, width: Int, height: Int, range: Range<Int>?) {
            if (range != null && camera.supportsSize(format, width, height)) {
                specs += ProbeSpec(camera.id, format, width, height, range)
            }
        }
        add(StreamFormat.YUV, 1280, 720, fps60 ?: fps30)
        add(StreamFormat.YUV, 1920, 1080, fps30)
        add(StreamFormat.YUV, 1920, 1080, fps60)
        add(StreamFormat.JPEG, 1280, 720, fps60 ?: fps30)
        add(StreamFormat.JPEG, 1920, 1080, fps30)
        add(StreamFormat.ENCODER_SURFACE, 1280, 720, fps60 ?: fps30)
        add(StreamFormat.ENCODER_SURFACE, 1920, 1080, fps30)

        // High-speed sessions are the only way to exceed the regular frame-rate cap on many devices.
        camera.highSpeedVideo
            .filter { it.fpsRange.lower == it.fpsRange.upper }
            .forEach { mode ->
                val base = ProbeSpec(camera.id, StreamFormat.ENCODER_SURFACE, mode.width, mode.height, mode.fpsRange, highSpeed = true)
                if (mode.fpsRange.upper > 60) specs += base.copy(encoderFpsCap = 60)
                specs += base
            }
        return specs
    }

    /** Prefers a fixed range such as 60-60 over a variable one such as 15-60. */
    private fun pickRange(ranges: List<Range<Int>>, fps: Int): Range<Int>? =
        ranges.filter { it.upper == fps }.maxByOrNull { it.lower }

    private suspend fun measureReader(device: CameraDevice, spec: ProbeSpec, handler: Handler): ProbeResult {
        val imageFormat = if (spec.format == StreamFormat.JPEG) ImageFormat.JPEG else ImageFormat.YUV_420_888
        val reader = ImageReader.newInstance(spec.width, spec.height, imageFormat, MAX_IMAGES)
        val frames = AtomicInteger()
        reader.setOnImageAvailableListener({ r ->
            try {
                r.acquireNextImage()?.close()
                frames.incrementAndGet()
            } catch (_: IllegalStateException) {
                // The reader was closed while a frame was in flight.
            }
        }, handler)
        try {
            return stream(device, spec, reader.surface, handler, frames)
        } finally {
            reader.close()
        }
    }

    private suspend fun measureEncoder(device: CameraDevice, spec: ProbeSpec, handler: Handler): ProbeResult {
        val frames = AtomicInteger()
        val codec = try {
            MediaCodec.createEncoderByType(MediaFormat.MIMETYPE_VIDEO_AVC)
        } catch (e: Exception) {
            return ProbeResult(spec, null, describe(e))
        }
        var surface: Surface? = null
        try {
            codec.setCallback(object : MediaCodec.Callback() {
                override fun onInputBufferAvailable(codec: MediaCodec, index: Int) = Unit

                override fun onOutputBufferAvailable(codec: MediaCodec, index: Int, info: MediaCodec.BufferInfo) {
                    if (info.flags and MediaCodec.BUFFER_FLAG_CODEC_CONFIG == 0) frames.incrementAndGet()
                    runCatching { codec.releaseOutputBuffer(index, false) }
                }

                override fun onError(codec: MediaCodec, e: MediaCodec.CodecException) {
                    Log.w(TAG, "Encoder error during probe", e)
                }

                override fun onOutputFormatChanged(codec: MediaCodec, format: MediaFormat) = Unit
            }, handler)
            codec.configure(encoderFormat(spec), null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
            surface = codec.createInputSurface()
            codec.start()
            return stream(device, spec, surface, handler, frames)
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            return ProbeResult(spec, null, describe(e))
        } finally {
            withContext(NonCancellable) {
                runCatching { codec.stop() }
                codec.release()
                surface?.release()
            }
        }
    }

    private fun encoderFormat(spec: ProbeSpec): MediaFormat =
        MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_AVC, spec.width, spec.height).apply {
            setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface)
            setInteger(MediaFormat.KEY_BIT_RATE, PROBE_BITRATE)
            setInteger(MediaFormat.KEY_FRAME_RATE, spec.encoderFpsCap ?: spec.fpsRange.upper)
            setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, 1)
            setInteger(MediaFormat.KEY_PRIORITY, 0)
            if (spec.highSpeed) setInteger(MediaFormat.KEY_OPERATING_RATE, spec.fpsRange.upper)
            spec.encoderFpsCap?.let { setFloat(MediaFormat.KEY_MAX_FPS_TO_ENCODER, it.toFloat()) }
        }

    /** Runs a repeating request into [surface] and returns the rate at which [frames] grows. */
    private suspend fun stream(
        device: CameraDevice,
        spec: ProbeSpec,
        surface: Surface,
        handler: Handler,
        frames: AtomicInteger,
    ): ProbeResult {
        var session: ProbeSession? = null
        try {
            val sessionType = if (spec.highSpeed) SessionConfiguration.SESSION_HIGH_SPEED else SessionConfiguration.SESSION_REGULAR
            session = withTimeoutOrNull(SESSION_TIMEOUT_MS) { createSession(device, surface, sessionType, handler) }
                ?: return ProbeResult(spec, null, "Timed out configuring the capture session")
            val request = device.createCaptureRequest(CameraDevice.TEMPLATE_RECORD).apply {
                addTarget(surface)
                set(CaptureRequest.CONTROL_AE_TARGET_FPS_RANGE, spec.fpsRange)
            }.build()
            val captureSession = session.session
            if (captureSession is CameraConstrainedHighSpeedCaptureSession) {
                captureSession.setRepeatingBurst(captureSession.createHighSpeedRequestList(request), null, handler)
            } else {
                captureSession.setRepeatingRequest(request, null, handler)
            }

            delay(WARMUP_MS)
            val startFrames = frames.get()
            val startNs = SystemClock.elapsedRealtimeNanos()
            delay(MEASURE_MS)
            val count = frames.get() - startFrames
            val elapsedNs = SystemClock.elapsedRealtimeNanos() - startNs
            return ProbeResult(spec, count * 1e9 / elapsedNs, null)
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            return ProbeResult(spec, null, describe(e))
        } finally {
            withContext(NonCancellable) {
                session?.let {
                    runCatching { it.session.stopRepeating() }
                    it.session.close()
                    withTimeoutOrNull(SESSION_TIMEOUT_MS) { it.closed.await() }
                }
            }
        }
    }

    private class ProbeSession(val session: CameraCaptureSession, val closed: CompletableDeferred<Unit>)

    private suspend fun createSession(
        device: CameraDevice,
        surface: Surface,
        sessionType: Int,
        handler: Handler,
    ): ProbeSession = suspendCancellableCoroutine { cont ->
        val closed = CompletableDeferred<Unit>()
        val callback = object : CameraCaptureSession.StateCallback() {
            override fun onConfigured(session: CameraCaptureSession) {
                if (cont.isActive) cont.resume(ProbeSession(session, closed)) else session.close()
            }

            override fun onConfigureFailed(session: CameraCaptureSession) {
                closed.complete(Unit)
                if (cont.isActive) {
                    cont.resumeWithException(IllegalStateException("Capture session configuration failed"))
                }
            }

            override fun onClosed(session: CameraCaptureSession) {
                closed.complete(Unit)
            }
        }
        val config = SessionConfiguration(sessionType, listOf(OutputConfiguration(surface)), handler.asExecutor(), callback)
        device.createCaptureSession(config)
    }

    @SuppressLint("MissingPermission") // Callers check the CAMERA permission first.
    private suspend fun openCamera(id: String, handler: Handler): CameraDevice =
        withTimeoutOrNull(OPEN_TIMEOUT_MS) {
            suspendCancellableCoroutine { cont ->
                manager.openCamera(id, object : CameraDevice.StateCallback() {
                    override fun onOpened(camera: CameraDevice) {
                        if (cont.isActive) cont.resume(camera) else camera.close()
                    }

                    override fun onDisconnected(camera: CameraDevice) {
                        camera.close()
                        if (cont.isActive) cont.resumeWithException(IllegalStateException("Camera $id disconnected"))
                    }

                    override fun onError(camera: CameraDevice, error: Int) {
                        camera.close()
                        if (cont.isActive) {
                            cont.resumeWithException(IllegalStateException("Camera $id error ${errorName(error)}"))
                        }
                    }
                }, handler)
            }
        } ?: throw IllegalStateException("Timed out opening camera $id")

    private fun Handler.asExecutor(): Executor = Executor { post(it) }

    private fun describe(e: Exception): String = e.message ?: e.javaClass.simpleName

    private fun errorName(error: Int): String = when (error) {
        CameraDevice.StateCallback.ERROR_CAMERA_IN_USE -> "CAMERA_IN_USE"
        CameraDevice.StateCallback.ERROR_MAX_CAMERAS_IN_USE -> "MAX_CAMERAS_IN_USE"
        CameraDevice.StateCallback.ERROR_CAMERA_DISABLED -> "CAMERA_DISABLED"
        CameraDevice.StateCallback.ERROR_CAMERA_DEVICE -> "CAMERA_DEVICE"
        CameraDevice.StateCallback.ERROR_CAMERA_SERVICE -> "CAMERA_SERVICE"
        else -> error.toString()
    }

    private companion object {
        const val TAG = "FrameRateProbe"
        const val MAX_IMAGES = 4
        const val PROBE_BITRATE = 8_000_000
        const val WARMUP_MS = 1_000L
        const val MEASURE_MS = 2_500L
        const val OPEN_TIMEOUT_MS = 5_000L
        const val SESSION_TIMEOUT_MS = 5_000L
    }
}
