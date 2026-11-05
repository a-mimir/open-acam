package dev.openacam.ui

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.os.SystemClock
import android.view.WindowManager
import android.widget.Toast
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.ContextCompat
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.core.view.isVisible
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.lifecycleScope
import androidx.lifecycle.repeatOnLifecycle
import dev.openacam.BuildConfig
import dev.openacam.R
import dev.openacam.databinding.ActivityMainBinding
import dev.openacam.settings.StreamingSettings
import dev.openacam.settings.StreamingSettings.ScreenMode
import dev.openacam.streaming.PairingManager
import dev.openacam.streaming.PhonePreview
import dev.openacam.streaming.PreviewInfo
import dev.openacam.streaming.StatusText
import dev.openacam.streaming.StreamingService
import dev.openacam.streaming.StreamingState
import dev.openacam.streaming.StreamingStatus
import dev.openacam.streaming.WifiStatus
import dev.openacam.ui.diagnostics.DiagnosticsActivity
import dev.openacam.ui.settings.SettingsActivity
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.launch

class MainActivity : AppCompatActivity() {

    private lateinit var binding: ActivityMainBinding
    private lateinit var previewBinder: PreviewBinder
    private var screenMode = ScreenMode.OFF
    private var lastState: UiState? = null
    /** In screen mode "black", a tap shows the app until this time ([SystemClock.uptimeMillis]). */
    private var blackSuspendedUntil = 0L

    private data class UiState(
        val status: StreamingStatus,
        val wifi: WifiStatus,
        val pin: String,
        val preview: PreviewInfo?,
        val microphone: Boolean,
    )

    private val permissions = registerForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
        // The microphone (audio) and notification permissions are optional; only the camera is required.
        if (isGranted(Manifest.permission.CAMERA)) {
            startServer()
        } else {
            Toast.makeText(this, R.string.main_camera_permission_needed, Toast.LENGTH_LONG).show()
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binding = ActivityMainBinding.inflate(layoutInflater)
        setContentView(binding.root)

        binding.versionText.text = getString(R.string.main_version, BuildConfig.VERSION_NAME)
        previewBinder = PreviewBinder(binding.previewView)
        binding.blackOverlay.setOnClickListener {
            blackSuspendedUntil = SystemClock.uptimeMillis() + BLACK_SUSPEND_MS
            lastState?.let(::render)
            binding.root.postDelayed({ lastState?.let(::render) }, BLACK_SUSPEND_MS)
        }
        binding.serverButton.setOnClickListener {
            if (StreamingState.status.value == StreamingStatus.Stopped) requestServerStart() else stopServer()
        }
        binding.diagnosticsButton.setOnClickListener {
            startActivity(DiagnosticsActivity.intent(this))
        }
        binding.settingsButton.setOnClickListener {
            startActivity(Intent(this, SettingsActivity::class.java))
        }

        val pin = PairingManager.get(this).pin
        lifecycleScope.launch {
            repeatOnLifecycle(Lifecycle.State.STARTED) {
                combine(StreamingState.status, StreamingState.wifi, pin, PhonePreview.info, StreamingState.microphone, ::UiState)
                    .collect(::render)
            }
        }

        if (savedInstanceState == null) handleIntent(intent)
    }

    override fun onStart() {
        super.onStart()
        screenMode = StreamingSettings.screenMode(this)
        lastState?.let(::render)
    }

    override fun onStop() {
        // Nobody sees the preview now; stop feeding it.
        previewBinder.show(null)
        super.onStop()
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handleIntent(intent)
    }

    /** The PC drives these extras over adb (see docs/protocol.md and CLAUDE.md). */
    private fun handleIntent(intent: Intent) {
        if (intent.getBooleanExtra(EXTRA_START_SERVER, false)) requestServerStart()
        if (intent.getBooleanExtra(EXTRA_RUN_DIAGNOSTICS, false)) {
            startActivity(DiagnosticsActivity.intent(this, runProbe = true))
        }
    }

    private fun render(state: UiState) {
        lastState = state
        val (status, wifi, pin, preview, microphone) = state
        val streaming = status is StreamingStatus.Streaming
        renderScreenMode(streaming, preview)
        renderStatus(status)
        binding.liveChip.isVisible = streaming
        binding.microphoneText.isVisible = microphone
        renderWifi(status, wifi, pin)

        // Starting is the main action while stopped; stopping is secondary.
        val stopped = status == StreamingStatus.Stopped
        binding.serverButton.setText(if (stopped) R.string.action_start_server else R.string.action_stop_server)
        binding.serverButton.setBackgroundResource(if (stopped) R.drawable.bg_button_primary else R.drawable.bg_button_secondary)
        binding.serverButton.setTextColor(getColor(if (stopped) R.color.oa_on_gradient else R.color.oa_text))
    }

    private fun renderStatus(status: StreamingStatus) {
        binding.statusTitle.text = StatusText.title(this, status)
        binding.statusText.text = StatusText.body(this, status)
        val chip = when (status) {
            StreamingStatus.Stopped -> Chip(R.string.main_chip_off, R.drawable.bg_chip_selected, R.drawable.dot_muted, R.color.oa_on_selected)
            StreamingStatus.Listening -> Chip(R.string.main_chip_on, R.drawable.bg_chip_selected, R.drawable.dot_primary, R.color.oa_on_selected)
            is StreamingStatus.Connected ->
                Chip(R.string.main_chip_connected, R.drawable.bg_chip_connected, R.drawable.dot_connected, R.color.oa_on_connected_container)
            is StreamingStatus.Streaming ->
                Chip(R.string.main_chip_live, R.drawable.bg_chip_live, R.drawable.dot_live, R.color.oa_on_live_container)
        }
        binding.statusChip.setText(chip.text)
        binding.statusChip.setBackgroundResource(chip.background)
        binding.statusChip.setTextColor(getColor(chip.textColor))
        binding.statusChip.setCompoundDrawablesRelativeWithIntrinsicBounds(chip.dot, 0, 0, 0)
    }

    private fun renderWifi(status: StreamingStatus, wifi: WifiStatus, pin: String) {
        binding.wifiCard.isVisible = status != StreamingStatus.Stopped
        val listening = wifi as? WifiStatus.Listening
        binding.wifiAddress.text = listening?.address.orEmpty()
        binding.pinGroup.isVisible = listening != null
        // Grouped for reading; read out digit by digit.
        binding.pinText.text = pin.chunked(3).joinToString(" ")
        binding.pinText.contentDescription = pin.toList().joinToString(" ")
        val problem = StatusText.wifiProblem(this, wifi)
        binding.wifiMessage.isVisible = problem != null
        binding.wifiMessage.text = problem
    }

    private data class Chip(val text: Int, val background: Int, val dot: Int, val textColor: Int)

    private fun renderScreenMode(streaming: Boolean, preview: PreviewInfo?) {
        if (streaming && screenMode != ScreenMode.OFF) {
            window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        } else {
            window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        }

        val showPreview = streaming && screenMode == ScreenMode.PREVIEW
        binding.previewCard.isVisible = showPreview && preview != null
        binding.previewView.isVisible = showPreview && preview?.size != null
        binding.previewUnavailableText.isVisible = showPreview && preview != null && preview.size == null
        previewBinder.show(if (showPreview) preview else null)

        val black = streaming && screenMode == ScreenMode.BLACK && SystemClock.uptimeMillis() >= blackSuspendedUntil
        if (binding.blackOverlay.isVisible != black) {
            binding.blackOverlay.isVisible = black
            window.attributes = window.attributes.apply {
                screenBrightness = if (black) BLACK_BRIGHTNESS else WindowManager.LayoutParams.BRIGHTNESS_OVERRIDE_NONE
            }
            val bars = WindowCompat.getInsetsController(window, binding.root)
            bars.systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            if (black) bars.hide(WindowInsetsCompat.Type.systemBars()) else bars.show(WindowInsetsCompat.Type.systemBars())
        }
    }

    private fun requestServerStart() {
        val missing = buildList {
            if (!isGranted(Manifest.permission.CAMERA)) add(Manifest.permission.CAMERA)
            if (!isGranted(Manifest.permission.RECORD_AUDIO)) add(Manifest.permission.RECORD_AUDIO)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU && !isGranted(Manifest.permission.POST_NOTIFICATIONS)) {
                add(Manifest.permission.POST_NOTIFICATIONS)
            }
        }
        if (missing.isEmpty()) startServer() else permissions.launch(missing.toTypedArray())
    }

    private fun startServer() {
        ContextCompat.startForegroundService(this, Intent(this, StreamingService::class.java))
    }

    private fun stopServer() {
        startService(Intent(this, StreamingService::class.java).setAction(StreamingService.ACTION_STOP))
    }

    private fun isGranted(permission: String): Boolean =
        ContextCompat.checkSelfPermission(this, permission) == PackageManager.PERMISSION_GRANTED

    companion object {
        const val EXTRA_START_SERVER = "dev.openacam.extra.START_SERVER"
        const val EXTRA_RUN_DIAGNOSTICS = "dev.openacam.extra.RUN_DIAGNOSTICS"
        private const val BLACK_SUSPEND_MS = 10_000L
        private const val BLACK_BRIGHTNESS = 0.01f
    }
}
