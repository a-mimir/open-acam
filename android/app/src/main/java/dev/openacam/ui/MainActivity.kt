package dev.openacam.ui

import android.content.Intent
import android.os.Bundle
import androidx.appcompat.app.AppCompatActivity
import dev.openacam.BuildConfig
import dev.openacam.R
import dev.openacam.databinding.ActivityMainBinding
import dev.openacam.ui.diagnostics.DiagnosticsActivity
import dev.openacam.ui.settings.SettingsActivity

class MainActivity : AppCompatActivity() {

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val binding = ActivityMainBinding.inflate(layoutInflater)
        setContentView(binding.root)

        binding.versionText.text = getString(R.string.main_version, BuildConfig.VERSION_NAME)
        binding.diagnosticsButton.setOnClickListener {
            startActivity(DiagnosticsActivity.intent(this))
        }
        binding.settingsButton.setOnClickListener {
            startActivity(Intent(this, SettingsActivity::class.java))
        }

        // Lets the PC run the full diagnostics over adb (see CLAUDE.md).
        if (savedInstanceState == null && intent.getBooleanExtra(EXTRA_RUN_DIAGNOSTICS, false)) {
            startActivity(DiagnosticsActivity.intent(this, runProbe = true))
        }
    }

    companion object {
        const val EXTRA_RUN_DIAGNOSTICS = "dev.openacam.extra.RUN_DIAGNOSTICS"
    }
}
