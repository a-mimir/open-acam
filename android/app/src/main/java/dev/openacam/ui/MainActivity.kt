package dev.openacam.ui

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.widget.Toast
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.ContextCompat
import androidx.core.view.isVisible
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.lifecycleScope
import androidx.lifecycle.repeatOnLifecycle
import dev.openacam.BuildConfig
import dev.openacam.R
import dev.openacam.databinding.ActivityMainBinding
import dev.openacam.streaming.PairingManager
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

    private val permissions = registerForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
        // The notification permission is optional; only the camera is required.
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
                combine(StreamingState.status, StreamingState.wifi, pin, ::Triple).collect { (status, wifi, currentPin) ->
                    render(status, wifi, currentPin)
                }
            }
        }

        if (savedInstanceState == null) handleIntent(intent)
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

    private fun render(status: StreamingStatus, wifi: WifiStatus, pin: String) {
        binding.statusText.text = StatusText.main(this, status)
        binding.serverButton.setText(
            if (status == StreamingStatus.Stopped) R.string.action_start_server else R.string.action_stop_server,
        )
        binding.wifiText.isVisible = status != StreamingStatus.Stopped
        binding.wifiText.text = StatusText.wifi(this, wifi, pin)
    }

    private fun requestServerStart() {
        val missing = buildList {
            if (!isGranted(Manifest.permission.CAMERA)) add(Manifest.permission.CAMERA)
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
    }
}
