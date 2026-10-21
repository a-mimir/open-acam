package dev.openacam.ui.diagnostics

import android.Manifest
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Bundle
import android.view.WindowManager
import android.widget.Toast
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.ContextCompat
import androidx.core.view.isVisible
import androidx.lifecycle.lifecycleScope
import androidx.lifecycle.withResumed
import dev.openacam.R
import dev.openacam.databinding.ActivityDiagnosticsBinding
import dev.openacam.diagnostics.CameraInspector
import dev.openacam.diagnostics.CodecInspector
import dev.openacam.diagnostics.DeviceInfo
import dev.openacam.diagnostics.DiagnosticsReport
import dev.openacam.diagnostics.DiagnosticsResult
import dev.openacam.diagnostics.FrameRateProbe
import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

class DiagnosticsActivity : AppCompatActivity() {

    private lateinit var binding: ActivityDiagnosticsBinding
    private var result: DiagnosticsResult? = null
    private var reportText = ""
    private var probeJob: Job? = null

    private val cameraPermission = registerForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (granted) startProbe() else binding.statusText.setText(R.string.diagnostics_permission_denied)
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binding = ActivityDiagnosticsBinding.inflate(layoutInflater)
        setContentView(binding.root)
        supportActionBar?.setDisplayHomeAsUpEnabled(true)

        binding.measureButton.setOnClickListener { requestProbe() }
        binding.copyButton.setOnClickListener { copyReport() }
        binding.shareButton.setOnClickListener { shareReport() }

        val runProbe = savedInstanceState == null && intent.getBooleanExtra(EXTRA_RUN_PROBE, false)
        lifecycleScope.launch {
            inspect()
            // Android blocks camera access while the activity is hidden (for example behind the lock screen).
            if (runProbe) lifecycle.withResumed { requestProbe() }
        }
    }

    override fun onStop() {
        super.onStop()
        if (probeJob?.isActive == true) {
            probeJob?.cancel()
            binding.statusText.setText(R.string.diagnostics_interrupted)
        }
    }

    override fun onSupportNavigateUp(): Boolean {
        finish()
        return true
    }

    private suspend fun inspect() {
        setBusy(true)
        binding.statusText.setText(R.string.diagnostics_inspecting)
        try {
            val inspected = withContext(Dispatchers.Default) {
                DiagnosticsResult(
                    device = DeviceInfo.collect(),
                    cameras = CameraInspector(applicationContext).inspect(),
                    encoders = CodecInspector.inspect(),
                    probes = null,
                    generatedAtMs = System.currentTimeMillis(),
                )
            }
            show(inspected)
            binding.statusText.setText(R.string.diagnostics_ready)
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            showError(e)
        } finally {
            setBusy(false)
        }
    }

    private fun requestProbe() {
        val granted = ContextCompat.checkSelfPermission(this, Manifest.permission.CAMERA) ==
            PackageManager.PERMISSION_GRANTED
        if (granted) startProbe() else cameraPermission.launch(Manifest.permission.CAMERA)
    }

    private fun startProbe() {
        val current = result ?: return
        if (probeJob?.isActive == true) return
        probeJob = lifecycleScope.launch {
            setBusy(true)
            // The probe takes about a minute; a screen timeout would stop the activity and abort it.
            window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
            val formatter = SummaryFormatter(this@DiagnosticsActivity)
            try {
                val probes = FrameRateProbe(applicationContext).run(current.cameras) { spec ->
                    binding.statusText.text = getString(R.string.diagnostics_measuring, spec.cameraId, formatter.label(spec))
                }
                show(current.copy(probes = probes, generatedAtMs = System.currentTimeMillis()))
                binding.statusText.setText(R.string.diagnostics_done)
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                showError(e)
            } finally {
                window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                setBusy(false)
            }
        }
    }

    private suspend fun show(newResult: DiagnosticsResult) {
        result = newResult
        reportText = DiagnosticsReport.render(newResult)
        binding.summaryText.text = SummaryFormatter(this).format(newResult)
        binding.reportText.text = reportText

        val text = reportText
        val saved = withContext(Dispatchers.IO) { runCatching { saveReport(text) }.getOrNull() }
        binding.savedPathText.isVisible = saved != null
        if (saved != null) binding.savedPathText.text = getString(R.string.diagnostics_saved_to, saved.absolutePath)
    }

    private fun showError(e: Exception) {
        binding.statusText.text = getString(R.string.diagnostics_error, e.message ?: e.javaClass.simpleName)
    }

    /** Writes the report to internal storage (read with `adb shell run-as`) and to app-specific external storage. */
    private fun saveReport(text: String): File {
        val name = "diagnostics-${SimpleDateFormat("yyyyMMdd-HHmmss", Locale.ROOT).format(Date())}.txt"
        val dirs = listOfNotNull(File(filesDir, REPORT_DIR), getExternalFilesDir(REPORT_DIR))
        dirs.forEach { dir ->
            dir.mkdirs()
            File(dir, name).writeText(text)
            File(dir, LATEST_FILE).writeText(text)
        }
        return File(dirs.last(), name)
    }

    private fun setBusy(busy: Boolean) {
        binding.progress.isVisible = busy
        binding.measureButton.isEnabled = !busy && result != null
        binding.copyButton.isEnabled = reportText.isNotEmpty()
        binding.shareButton.isEnabled = reportText.isNotEmpty()
    }

    private fun copyReport() {
        if (reportText.isEmpty()) return
        val clipboard = getSystemService(ClipboardManager::class.java)
        clipboard.setPrimaryClip(ClipData.newPlainText(getString(R.string.diagnostics_title), reportText))
        Toast.makeText(this, R.string.diagnostics_copied, Toast.LENGTH_SHORT).show()
    }

    private fun shareReport() {
        if (reportText.isEmpty()) return
        val send = Intent(Intent.ACTION_SEND)
            .setType("text/plain")
            .putExtra(Intent.EXTRA_SUBJECT, getString(R.string.diagnostics_title))
            .putExtra(Intent.EXTRA_TEXT, reportText)
        startActivity(Intent.createChooser(send, getString(R.string.diagnostics_share)))
    }

    companion object {
        private const val EXTRA_RUN_PROBE = "dev.openacam.extra.RUN_PROBE"
        private const val REPORT_DIR = "diagnostics"
        private const val LATEST_FILE = "latest.txt"

        fun intent(context: Context, runProbe: Boolean = false): Intent =
            Intent(context, DiagnosticsActivity::class.java).putExtra(EXTRA_RUN_PROBE, runProbe)
    }
}
