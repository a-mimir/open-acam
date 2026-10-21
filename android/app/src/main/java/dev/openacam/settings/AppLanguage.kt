package dev.openacam.settings

import androidx.appcompat.app.AppCompatDelegate
import androidx.core.os.LocaleListCompat

/** In-app language choice. [value] matches `@array/language_values`. */
enum class AppLanguage(val value: String) {
    SYSTEM("system"),
    ENGLISH("en"),
    SPANISH("es");

    /** Applies the language to every activity; AppCompat persists it and recreates visible activities. */
    fun apply() {
        val locales = if (this == SYSTEM) {
            LocaleListCompat.getEmptyLocaleList()
        } else {
            LocaleListCompat.forLanguageTags(value)
        }
        AppCompatDelegate.setApplicationLocales(locales)
    }

    companion object {
        fun current(): AppLanguage {
            val locales = AppCompatDelegate.getApplicationLocales()
            if (locales.isEmpty) return SYSTEM
            return when (locales[0]?.language) {
                ENGLISH.value -> ENGLISH
                SPANISH.value -> SPANISH
                else -> SYSTEM
            }
        }

        fun fromValue(value: String): AppLanguage = entries.firstOrNull { it.value == value } ?: SYSTEM
    }
}
