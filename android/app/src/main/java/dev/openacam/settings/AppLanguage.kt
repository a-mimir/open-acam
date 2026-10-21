package dev.openacam.settings

import android.content.Context
import android.content.res.Configuration
import android.os.Build
import android.os.LocaleList
import androidx.appcompat.app.AppCompatDelegate
import androidx.core.content.edit
import androidx.core.os.LocaleListCompat
import androidx.preference.PreferenceManager

/** In-app language choice. [value] matches `@array/language_values`. */
enum class AppLanguage(val value: String) {
    SYSTEM("system"),
    ENGLISH("en"),
    SPANISH("es");

    /**
     * Applies the language to every activity; AppCompat persists it and recreates visible activities.
     * The choice is also saved for services, which AppCompat does not localize before Android 13.
     */
    fun apply(context: Context) {
        PreferenceManager.getDefaultSharedPreferences(context).edit { putString(PREFERENCE_KEY, value) }
        val locales = if (this == SYSTEM) {
            LocaleListCompat.getEmptyLocaleList()
        } else {
            LocaleListCompat.forLanguageTags(value)
        }
        AppCompatDelegate.setApplicationLocales(locales)
    }

    companion object {
        private const val PREFERENCE_KEY = "app_language"

        fun current(): AppLanguage {
            val locales = AppCompatDelegate.getApplicationLocales()
            if (locales.isEmpty) return SYSTEM
            return when (locales[0]?.language) {
                ENGLISH.value -> ENGLISH
                SPANISH.value -> SPANISH
                else -> SYSTEM
            }
        }

        fun fromValue(value: String?): AppLanguage = entries.firstOrNull { it.value == value } ?: SYSTEM

        fun saved(context: Context): AppLanguage =
            fromValue(PreferenceManager.getDefaultSharedPreferences(context).getString(PREFERENCE_KEY, null))
    }
}

/** Returns a context using the in-app language. Android 13+ already applies it to every context. */
fun Context.withAppLanguage(): Context {
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) return this
    val language = AppLanguage.saved(this)
    if (language == AppLanguage.SYSTEM) return this
    val configuration = Configuration(resources.configuration)
    configuration.setLocales(LocaleList.forLanguageTags(language.value))
    return createConfigurationContext(configuration)
}
