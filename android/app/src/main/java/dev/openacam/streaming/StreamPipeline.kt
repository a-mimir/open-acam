package dev.openacam.streaming

import android.content.Context
import android.hardware.camera2.CameraCaptureSession
import android.hardware.camera2.CameraConstrainedHighSpeedCaptureSession
import android.hardware.camera2.CameraDevice
import android.hardware.camera2.CameraManager
import android.hardware.camera2.CaptureRequest
import android.hardware.camera2.TotalCaptureResult
import android.hardware.camera2.params.SessionConfiguration
import android.os.Handler
import android.os.HandlerThread
import android.util.Range
import android.view.Surface
import dev.openacam.camera.CameraCatalog
import dev.openacam.camera.CameraControls
import dev.openacam.camera.ControlCapabilities
import dev.openacam.camera.MeasuredValues
import dev.openacam.camera.OpenedCamera
import dev.openacam.camera.OpenedSession
import dev.openacam.camera.SessionKind
import dev.openacam.camera.StreamPlan
import dev.openacam.camera.applyControls
import dev.openacam.camera.createSessionAsync
import dev.openacam.camera.openCameraAsync
import dev.openacam.camera.toMeasuredValues
import dev.openacam.encoder.H264Encoder
import dev.openacam.encoder.H264Settings
import dev.openacam.encoder.MjpegEncoder
import dev.openacam.protocol.EncodedFrame
import dev.openacam.protocol.ErrorCode
import dev.openacam.protocol.VideoCodec
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

class PipelineException(val code: String, message: String) : Exception(message)

/** Camera → encoder → [sink]. One pipeline per connected PC; [start] replaces any running stream. */
class StreamPipeline(
    context: Context,
    private val catalog: CameraCatalog,
    private val sink: (EncodedFrame) -> Unit,
    /** Called from camera or encoder threads when the running stream breaks. */
    private val onFailure: (code: String, message: String) -> Unit,
) {
    private val manager = context.getSystemService(CameraManager::class.java)
    private val cameraThread = HandlerThread("PipelineCamera").apply { start() }
    private val encoderThread = HandlerThread("PipelineEncoder").apply { start() }
    private val cameraHandler = Handler(cameraThread.looper)
    private val encoderHandler = Handler(encoderThread.looper)
    private val mutex = Mutex()

    private var camera: OpenedCamera? = null
    private var session: OpenedSession? = null
    private var surface: Surface? = null
    private var plan: StreamPlan? = null
    @Volatile private var h264: H264Encoder? = null
    private var mjpeg: MjpegEncoder? = null

    /** What the camera reported for the latest frame (auto exposure and autofocus results). */
    @Volatile var measured: MeasuredValues? = null
        private set

    private val captureCallback = object : CameraCaptureSession.CaptureCallback() {
        override fun onCaptureCompleted(session: CameraCaptureSession, request: CaptureRequest, result: TotalCaptureResult) {
            measured = result.toMeasuredValues()
        }
    }

    /**
     * Starts streaming with [controls]; [available] is what the stream honors.
     * @throws PipelineException with an [ErrorCode] when the encoder or the camera cannot start.
     */
    suspend fun start(plan: StreamPlan, controls: CameraControls, available: ControlCapabilities) = mutex.withLock {
        stopLocked()
        val surface = try {
            startEncoder(plan)
        } catch (e: Exception) {
            stopLocked()
            throw PipelineException(ErrorCode.ENCODER_ERROR, "Cannot start the encoder: ${e.message}")
        }
        try {
            val opened = manager.openCameraAsync(plan.camera.id, cameraHandler) { onFailure(ErrorCode.CAMERA_ERROR, it) }
            camera = opened
            val sessionType = when (plan.sessionKind) {
                SessionKind.REGULAR -> SessionConfiguration.SESSION_REGULAR
                SessionKind.HIGH_SPEED -> SessionConfiguration.SESSION_HIGH_SPEED
            }
            val openedSession = opened.device.createSessionAsync(surface, sessionType, cameraHandler)
            session = openedSession
            this.surface = surface
            this.plan = plan
            startRepeating(opened.device, openedSession.session, surface, plan, controls, available)
        } catch (e: CancellationException) {
            stopLocked()
            throw e
        } catch (e: Exception) {
            stopLocked()
            throw PipelineException(ErrorCode.CAMERA_ERROR, e.message ?: e.javaClass.simpleName)
        }
    }

    fun requestKeyframe() {
        h264?.requestKeyframe()
    }

    /** Applies new control values to the running stream. Returns false when nothing is streaming or the camera refused. */
    suspend fun setControls(controls: CameraControls, available: ControlCapabilities): Boolean = mutex.withLock {
        val device = camera?.device ?: return@withLock false
        val running = session?.session ?: return@withLock false
        val target = surface ?: return@withLock false
        val current = plan ?: return@withLock false
        try {
            startRepeating(device, running, target, current, controls, available)
            true
        } catch (e: Exception) {
            onFailure(ErrorCode.CAMERA_ERROR, "Cannot apply the camera controls: ${e.message}")
            false
        }
    }

    suspend fun stop() = mutex.withLock { stopLocked() }

    /** Releases the threads. The pipeline cannot be used afterwards. */
    fun release() {
        cameraThread.quitSafely()
        encoderThread.quitSafely()
    }

    private fun startEncoder(plan: StreamPlan): Surface {
        val config = plan.config
        val onEncoderError: (String) -> Unit = { onFailure(ErrorCode.ENCODER_ERROR, it) }
        return when (config.codec) {
            VideoCodec.H264 -> {
                val settings = H264Settings(
                    width = config.width,
                    height = config.height,
                    fps = config.fps,
                    bitrate = config.bitrate,
                    keyframeIntervalMs = config.keyframeIntervalMs,
                    inputFps = plan.fpsRange.upper,
                )
                val encoderName = checkNotNull(catalog.h264EncoderName) { "No H.264 encoder" }
                val encoder = H264Encoder(encoderName, settings, sink, onEncoderError)
                h264 = encoder
                encoder.start(encoderHandler)
                encoder.inputSurface
            }
            VideoCodec.MJPEG -> {
                val encoder = MjpegEncoder(config.width, config.height, config.jpegQuality, sink, onEncoderError)
                mjpeg = encoder
                encoder.start(encoderHandler)
                encoder.surface
            }
        }
    }

    private fun startRepeating(
        device: CameraDevice,
        session: CameraCaptureSession,
        surface: Surface,
        plan: StreamPlan,
        controls: CameraControls,
        available: ControlCapabilities,
    ) {
        val request = device.createCaptureRequest(CameraDevice.TEMPLATE_RECORD).apply {
            addTarget(surface)
            set(CaptureRequest.CONTROL_AE_TARGET_FPS_RANGE, Range(plan.fpsRange.lower, plan.fpsRange.upper))
            applyControls(controls, available, plan.camera, plan)
        }.build()
        if (session is CameraConstrainedHighSpeedCaptureSession) {
            session.setRepeatingBurst(session.createHighSpeedRequestList(request), captureCallback, cameraHandler)
        } else {
            session.setRepeatingRequest(request, captureCallback, cameraHandler)
        }
    }

    /** Camera first, then the encoders, so the camera never writes into a released surface. */
    private suspend fun stopLocked() {
        session?.close()
        session = null
        surface = null
        plan = null
        measured = null
        camera?.close()
        camera = null
        h264?.stop()
        h264 = null
        mjpeg?.stop()
        mjpeg = null
    }
}
