package dev.openacam.diagnostics

import android.os.Build
import dev.openacam.BuildConfig

data class DeviceInfo(
    val manufacturer: String,
    val model: String,
    val device: String,
    val hardware: String,
    val socModel: String?,
    val androidRelease: String,
    val sdkInt: Int,
    val buildDisplay: String,
    val appVersion: String,
) {
    companion object {
        fun collect(): DeviceInfo = DeviceInfo(
            manufacturer = Build.MANUFACTURER,
            model = Build.MODEL,
            device = Build.DEVICE,
            hardware = Build.HARDWARE,
            socModel = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) Build.SOC_MODEL else null,
            androidRelease = Build.VERSION.RELEASE,
            sdkInt = Build.VERSION.SDK_INT,
            buildDisplay = Build.DISPLAY,
            appVersion = BuildConfig.VERSION_NAME,
        )
    }
}
