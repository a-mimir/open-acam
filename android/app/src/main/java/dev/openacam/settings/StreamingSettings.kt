package dev.openacam.settings

import android.content.Context
import androidx.preference.PreferenceManager

/** Keys of the streaming preferences in res/xml/preferences.xml. */
object StreamingSettings {
    const val KEY_WIFI_ENABLED = "wifi_enabled"
    const val KEY_FORGET_PAIRED = "forget_paired"
    const val KEY_SCREEN_MODE = "screen_mode"

    /** What the main screen does while streaming. Values match res/values/arrays.xml screen_mode_values. */
    enum class ScreenMode(val value: String) {
        /** The screen times out as usual; streaming goes on with the phone locked. */
        OFF("off"),
        /** Stays on, black and dimmed: keeps the app in front without lighting the room. */
        BLACK("black"),
        PREVIEW("preview"),
    }

    fun screenMode(context: Context): ScreenMode {
        val value = PreferenceManager.getDefaultSharedPreferences(context).getString(KEY_SCREEN_MODE, null)
        return ScreenMode.entries.firstOrNull { it.value == value } ?: ScreenMode.OFF
    }

    /** WiFi is off by default: it opens a port to the whole local network. */
    fun isWifiEnabled(context: Context): Boolean =
        PreferenceManager.getDefaultSharedPreferences(context).getBoolean(KEY_WIFI_ENABLED, false)
}
