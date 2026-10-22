package dev.openacam.settings

import android.content.Context
import androidx.preference.PreferenceManager

/** Keys of the streaming preferences in res/xml/preferences.xml. */
object StreamingSettings {
    const val KEY_WIFI_ENABLED = "wifi_enabled"
    const val KEY_FORGET_PAIRED = "forget_paired"

    /** WiFi is off by default: it opens a port to the whole local network. */
    fun isWifiEnabled(context: Context): Boolean =
        PreferenceManager.getDefaultSharedPreferences(context).getBoolean(KEY_WIFI_ENABLED, false)
}
