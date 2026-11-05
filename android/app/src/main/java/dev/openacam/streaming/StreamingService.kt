package dev.openacam.streaming

import android.Manifest
import android.app.NotificationManager
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.SharedPreferences
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.net.wifi.WifiManager
import android.os.Build
import android.os.IBinder
import android.os.PowerManager
import android.util.Log
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import androidx.preference.PreferenceManager
import dev.openacam.camera.CameraCatalogReader
import dev.openacam.protocol.Protocol
import dev.openacam.settings.StreamingSettings
import dev.openacam.settings.withAppLanguage
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.launch

/**
 * Foreground service that owns the servers (USB always, WiFi when allowed in the settings). Streaming must
 * live in a camera-type foreground service: Android blocks the camera for background apps and EMUI kills
 * them aggressively.
 */
class StreamingService : Service() {

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private var sessions: SessionManager? = null
    private var usbServer: UsbServer? = null
    private var wifiServer: WifiServer? = null
    private var advertiser: NsdAdvertiser? = null
    private var networkMonitor: WifiNetworkMonitor? = null
    private var statusJob: Job? = null
    private var wakeLock: PowerManager.WakeLock? = null
    private var wifiLock: WifiManager.WifiLock? = null
    private var multicastLock: WifiManager.MulticastLock? = null

    private val preferenceListener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
        if (key == StreamingSettings.KEY_WIFI_ENABLED) updateWifiServer()
    }

    override fun attachBaseContext(base: Context) {
        super.attachBaseContext(base.withAppLanguage())
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) shutdown() else startServer()
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        stopServers()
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
        if (sessions != null) return

        try {
            val catalog = CameraCatalogReader(this).read()
            val manager = SessionManager(applicationContext, catalog, PairingManager.get(this), scope, StreamingState::update)
            sessions = manager
            usbServer = UsbServer(manager).also { it.start() }
        } catch (e: Exception) {
            Log.e(TAG, "Cannot start the stream server", e)
            shutdown()
            return
        }
        StreamingState.update(StreamingStatus.Listening)
        PreferenceManager.getDefaultSharedPreferences(this).registerOnSharedPreferenceChangeListener(preferenceListener)
        updateWifiServer()
        statusJob = scope.launch {
            combine(StreamingState.status, StreamingState.microphone, ::Pair).collect { (status, microphone) ->
                if (status == StreamingStatus.Stopped) return@collect
                getSystemService(NotificationManager::class.java).notify(
                    StreamingNotifications.NOTIFICATION_ID,
                    StreamingNotifications.build(this@StreamingService, status, microphone),
                )
                updateLocks(status)
            }
        }
    }

    /** Starts or stops the WiFi server to match the "Allow WiFi connections" setting. */
    @Synchronized
    private fun updateWifiServer() {
        val manager = sessions ?: return
        val enabled = StreamingSettings.isWifiEnabled(this)
        if (enabled && wifiServer == null) {
            try {
                wifiServer = WifiServer(manager).also { it.start() }
            } catch (e: Exception) {
                Log.e(TAG, "Cannot start the WiFi server", e)
                StreamingState.updateWifi(WifiStatus.Failed(e.message ?: e.javaClass.simpleName))
                return
            }
            advertiser = NsdAdvertiser(this, PhoneIdentity.id(this)).also { it.start() }
            networkMonitor = WifiNetworkMonitor(this) { address ->
                StreamingState.updateWifi(if (address == null) WifiStatus.NoNetwork else WifiStatus.Listening(address, Protocol.WIFI_PORT))
            }.also { it.start() }
        } else if (!enabled) {
            stopWifiServer()
            manager.close(Transport.WIFI)
        }
        updateLocks(StreamingState.status.value)
    }

    @Synchronized
    private fun stopWifiServer() {
        networkMonitor?.stop()
        networkMonitor = null
        advertiser?.stop()
        advertiser = null
        wifiServer?.stop()
        wifiServer = null
        StreamingState.updateWifi(WifiStatus.Disabled)
    }

    private fun shutdown() {
        stopServers()
        ServiceCompat.stopForeground(this, ServiceCompat.STOP_FOREGROUND_REMOVE)
        stopSelf()
    }

    private fun stopServers() {
        PreferenceManager.getDefaultSharedPreferences(this).unregisterOnSharedPreferenceChangeListener(preferenceListener)
        statusJob?.cancel()
        statusJob = null
        stopWifiServer()
        usbServer?.stop()
        usbServer = null
        sessions?.closeAll()
        sessions = null
        updateLocks(StreamingStatus.Stopped)
        StreamingState.update(StreamingStatus.Stopped)
    }

    /**
     * Keeps the CPU running while streaming, so the stream survives the screen turning off, and keeps WiFi
     * out of power saving while streaming over it (power saving adds tens of milliseconds of latency).
     * While the WiFi server waits for a PC, a multicast lock keeps mDNS queries coming in with the screen
     * off; WiFi drivers drop multicast in power saving.
     */
    @Synchronized
    private fun updateLocks(status: StreamingStatus) {
        val streaming = status is StreamingStatus.Streaming
        if (streaming && wakeLock == null) {
            wakeLock = getSystemService(PowerManager::class.java)
                .newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "OpenACam:streaming")
                .apply {
                    setReferenceCounted(false)
                    acquire(LOCK_TIMEOUT_MS)
                }
        } else if (!streaming) {
            wakeLock?.let { if (it.isHeld) it.release() }
            wakeLock = null
        }

        val overWifi = status is StreamingStatus.Streaming && status.transport == Transport.WIFI
        if (overWifi && wifiLock == null) {
            wifiLock = applicationContext.getSystemService(WifiManager::class.java)
                .createWifiLock(WifiManager.WIFI_MODE_FULL_LOW_LATENCY, "OpenACam:streaming")
                .apply {
                    setReferenceCounted(false)
                    acquire()
                }
        } else if (!overWifi) {
            wifiLock?.let { if (it.isHeld) it.release() }
            wifiLock = null
        }

        val discoverable = wifiServer != null && status != StreamingStatus.Stopped && status !is StreamingStatus.Streaming
        if (discoverable && multicastLock == null) {
            multicastLock = applicationContext.getSystemService(WifiManager::class.java)
                .createMulticastLock("OpenACam:discovery")
                .apply {
                    setReferenceCounted(false)
                    acquire()
                }
        } else if (!discoverable) {
            multicastLock?.let { if (it.isHeld) it.release() }
            multicastLock = null
        }
    }

    /** Android 11+ only lets a foreground service record if its type includes the microphone. */
    private fun foregroundServiceType(): Int {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.R) return 0
        val microphone = ContextCompat.checkSelfPermission(this, Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED
        return ServiceInfo.FOREGROUND_SERVICE_TYPE_CAMERA or
            if (microphone) ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE else 0
    }

    companion object {
        const val ACTION_STOP = "dev.openacam.action.STOP"
        private const val TAG = "StreamingService"
        private const val LOCK_TIMEOUT_MS = 12 * 60 * 60 * 1000L
    }
}
