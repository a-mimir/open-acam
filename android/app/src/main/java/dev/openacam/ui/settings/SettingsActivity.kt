package dev.openacam.ui.settings

import android.os.Bundle
import androidx.appcompat.app.AppCompatActivity
import androidx.preference.ListPreference
import androidx.preference.PreferenceFragmentCompat
import dev.openacam.R
import dev.openacam.settings.AppLanguage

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
    }

    private companion object {
        const val KEY_LANGUAGE = "language"
    }
}
