package dev.openacam.camera

import android.annotation.SuppressLint
import android.hardware.camera2.CameraCaptureSession
import android.hardware.camera2.CameraDevice
import android.hardware.camera2.CameraManager
import android.hardware.camera2.params.OutputConfiguration
import android.hardware.camera2.params.SessionConfiguration
import android.os.Handler
import android.view.Surface
import java.util.concurrent.Executor
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull

// Coroutine wrappers around the Camera2 callbacks.

class OpenedCamera(val device: CameraDevice, private val closed: CompletableDeferred<Unit>) {
    /** Closes the device and waits until the HAL has released it. */
    suspend fun close(timeoutMs: Long = CLOSE_TIMEOUT_MS) = withContext(NonCancellable) {
        device.close()
        withTimeoutOrNull(timeoutMs) { closed.await() }
    }
}

class OpenedSession(val session: CameraCaptureSession, private val closed: CompletableDeferred<Unit>) {
    suspend fun close(timeoutMs: Long = CLOSE_TIMEOUT_MS) = withContext(NonCancellable) {
        runCatching { session.stopRepeating() }
        session.close()
        withTimeoutOrNull(timeoutMs) { closed.await() }
    }
}

private const val OPEN_TIMEOUT_MS = 5_000L
private const val CLOSE_TIMEOUT_MS = 2_000L

/**
 * Opens a camera. [onLost] is called if the camera disconnects or fails after it was opened.
 * Callers must hold the CAMERA permission.
 */
@SuppressLint("MissingPermission")
suspend fun CameraManager.openCameraAsync(
    id: String,
    handler: Handler,
    onLost: (String) -> Unit = {},
): OpenedCamera = withTimeoutOrNull(OPEN_TIMEOUT_MS) {
    suspendCancellableCoroutine { cont ->
        val closed = CompletableDeferred<Unit>()
        openCamera(id, object : CameraDevice.StateCallback() {
            override fun onOpened(camera: CameraDevice) {
                if (cont.isActive) cont.resume(OpenedCamera(camera, closed)) else camera.close()
            }

            override fun onClosed(camera: CameraDevice) {
                closed.complete(Unit)
            }

            override fun onDisconnected(camera: CameraDevice) {
                camera.close()
                fail("Camera $id disconnected")
            }

            override fun onError(camera: CameraDevice, error: Int) {
                camera.close()
                fail("Camera $id error ${cameraErrorName(error)}")
            }

            private fun fail(message: String) {
                if (cont.isActive) cont.resumeWithException(IllegalStateException(message)) else onLost(message)
            }
        }, handler)
    }
} ?: throw IllegalStateException("Timed out opening camera $id")

/** Creates a capture session with a single output. [sessionType] is a [SessionConfiguration] session type. */
suspend fun CameraDevice.createSessionAsync(surface: Surface, sessionType: Int, handler: Handler): OpenedSession =
    createSessionAsync(listOf(surface), sessionType, handler)

/** Creates a capture session with [surfaces] as outputs. [sessionType] is a [SessionConfiguration] session type. */
suspend fun CameraDevice.createSessionAsync(surfaces: List<Surface>, sessionType: Int, handler: Handler): OpenedSession =
    withTimeoutOrNull(OPEN_TIMEOUT_MS) {
        suspendCancellableCoroutine { cont ->
            val closed = CompletableDeferred<Unit>()
            val callback = object : CameraCaptureSession.StateCallback() {
                override fun onConfigured(session: CameraCaptureSession) {
                    if (cont.isActive) cont.resume(OpenedSession(session, closed)) else session.close()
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
            val outputs = surfaces.map { OutputConfiguration(it) }
            val config = SessionConfiguration(sessionType, outputs, handler.asExecutor(), callback)
            createCaptureSession(config)
        }
    } ?: throw IllegalStateException("Timed out configuring the capture session")

fun Handler.asExecutor(): Executor = Executor { post(it) }

fun cameraErrorName(error: Int): String = when (error) {
    CameraDevice.StateCallback.ERROR_CAMERA_IN_USE -> "CAMERA_IN_USE"
    CameraDevice.StateCallback.ERROR_MAX_CAMERAS_IN_USE -> "MAX_CAMERAS_IN_USE"
    CameraDevice.StateCallback.ERROR_CAMERA_DISABLED -> "CAMERA_DISABLED"
    CameraDevice.StateCallback.ERROR_CAMERA_DEVICE -> "CAMERA_DEVICE"
    CameraDevice.StateCallback.ERROR_CAMERA_SERVICE -> "CAMERA_SERVICE"
    else -> error.toString()
}
