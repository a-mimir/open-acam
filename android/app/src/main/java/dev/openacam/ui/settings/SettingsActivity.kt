package dev.openacam.ui.settings

import android.os.Bundle
import androidx.appcompat.app.AppCompatActivity
import android.widget.Toast
import androidx.preference.ListPreference
import androidx.preference.Preference
import androidx.preference.PreferenceFragmentCompat
import dev.openacam.R
import dev.openacam.settings.AppLanguage
import dev.openacam.settings.StreamingSettings
import dev.openacam.streaming.PairingManager

class SettingsActivity : AppCompatActivity() {

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        supportActionBar?.setDisplayHomeAsUpEnabled(true)
        if (savedInstanceState == null) {
            supportFragmentManager.beginTransaction()
                .replace(android.R.id.content, SettingsFragment())
                .commit()
        }
    }

    override fun onSupportNavigateUp(): Boolean {
        finish()
        return true
    }
}

class SettingsFragment : PreferenceFragmentCompat() {

    override fun onCreatePreferences(savedInstanceState: Bundle?, rootKey: String?) {
        setPreferencesFromResource(R.xml.preferences, rootKey)

        // AppCompat stores the language itself, so the preference only mirrors it.
        findPreference<ListPreference>(KEY_LANGUAGE)?.apply {
            value = AppLanguage.current().value
            setOnPreferenceChangeListener { _, newValue ->
                AppLanguage.fromValue(newValue as String).apply(requireContext())
                true
            }
        }

        findPreference<Preference>(StreamingSettings.KEY_FORGET_PAIRED)?.apply {
            updateForgetSummary(this)
            setOnPreferenceClickListener {
                PairingManager.get(requireContext()).forgetAll()
                updateForgetSummary(this)
                Toast.makeText(requireContext(), R.string.pref_forget_done, Toast.LENGTH_SHORT).show()
                true
            }
        }
    }

    private fun updateForgetSummary(preference: Preference) {
        val count = PairingManager.get(requireContext()).pairedCount
        preference.summary = getString(R.string.pref_forget_summary, count)
        preference.isEnabled = count > 0
    }

    private companion object {
        const val KEY_LANGUAGE = "language"
    }
}
