package dev.openacam.streaming

import android.app.NotificationManager
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import android.os.PowerManager
import android.util.Log
import androidx.core.app.ServiceCompat
import dev.openacam.camera.CameraCatalogReader
import dev.openacam.settings.withAppLanguage
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch

/**
 * Foreground service that owns the [StreamServer]. Streaming must live in a camera-type foreground
 * service: Android blocks the camera for background apps and EMUI kills them aggressively.
 */
class StreamingService : Service() {

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private var server: StreamServer? = null
    private var statusJob: Job? = null
    private var wakeLock: PowerManager.WakeLock? = null

    override fun attachBaseContext(base: Context) {
        super.attachBaseContext(base.withAppLanguage())
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) shutdown() else startServer()
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        statusJob?.cancel()
        server?.stop()
        server = null
        releaseWakeLock()
        StreamingState.update(StreamingStatus.Stopped)
        scope.cancel()
        super.onDestroy()
    }

    private fun startServer() {
        // startForeground must follow every startForegroundService call, even when already running.
        StreamingNotifications.ensureChannel(this)
        val current = StreamingState.status.value.takeUnless { it == StreamingStatus.Stopped } ?: StreamingStatus.Listening
        ServiceCompat.startForeground(
            this,
            StreamingNotifications.NOTIFICATION_ID,
            StreamingNotifications.build(this, current),
            foregroundServiceType(),
        )
        if (server != null) return

        try {
            val catalog = CameraCatalogReader(this).read()
            server = StreamServer(applicationContext, catalog, scope, StreamingState::update).also { it.start() }
        } catch (e: Exception) {
            Log.e(TAG, "Cannot start the stream server", e)
            shutdown()
            return
        }
        StreamingState.update(StreamingStatus.Listening)
        statusJob = scope.launch {
            StreamingState.status.collect { status ->
                if (status == StreamingStatus.Stopped) return@collect
                getSystemService(NotificationManager::class.java)
                    .notify(StreamingNotifications.NOTIFICATION_ID, StreamingNotifications.build(this@StreamingService, status))
                updateWakeLock(status)
            }
        }
    }

    private fun shutdown() {
        statusJob?.cancel()
        statusJob = null
        server?.stop()
        server = null
        releaseWakeLock()
        StreamingState.update(StreamingStatus.Stopped)
        ServiceCompat.stopForeground(this, ServiceCompat.STOP_FOREGROUND_REMOVE)
        stopSelf()
    }

    /** Keeps the CPU running while streaming, so the stream survives the screen turning off. */
    @Synchronized
    private fun updateWakeLock(status: StreamingStatus) {
        if (status !is StreamingStatus.Streaming) {
            releaseWakeLock()
            return
        }
        if (wakeLock == null) {
            wakeLock = getSystemService(PowerManager::class.java)
                .newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "OpenACam:streaming")
                .apply {
                    setReferenceCounted(false)
                    acquire(WAKE_LOCK_TIMEOUT_MS)
                }
        }
    }

    @Synchronized
    private fun releaseWakeLock() {
        wakeLock?.let { if (it.isHeld) it.release() }
        wakeLock = null
    }

    private fun foregroundServiceType(): Int =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) ServiceInfo.FOREGROUND_SERVICE_TYPE_CAMERA else 0

    companion object {
        const val ACTION_STOP = "dev.openacam.action.STOP"
        private const val TAG = "StreamingService"
        private const val WAKE_LOCK_TIMEOUT_MS = 12 * 60 * 60 * 1000L
    }
}
