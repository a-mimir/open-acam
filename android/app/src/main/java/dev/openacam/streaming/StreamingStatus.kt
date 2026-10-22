package dev.openacam.streaming

import android.content.Context
import dev.openacam.R
import dev.openacam.protocol.StreamConfig
import dev.openacam.protocol.VideoCodec
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

sealed interface StreamingStatus {
    data object Stopped : StreamingStatus
    data object Listening : StreamingStatus
    data class Connected(val clientName: String, val transport: Transport) : StreamingStatus
    data class Streaming(val clientName: String, val config: StreamConfig, val transport: Transport) : StreamingStatus
}

sealed interface WifiStatus {
    data object Disabled : WifiStatus
    data object NoNetwork : WifiStatus
    data class Listening(val address: String, val port: Int) : WifiStatus
    data class Failed(val reason: String) : WifiStatus
}

/** Process-wide streaming status, written by the service and observed by the UI. */
object StreamingState {
    private val mutableStatus = MutableStateFlow<StreamingStatus>(StreamingStatus.Stopped)
    private val mutableWifi = MutableStateFlow<WifiStatus>(WifiStatus.Disabled)
    val status: StateFlow<StreamingStatus> = mutableStatus.asStateFlow()
    val wifi: StateFlow<WifiStatus> = mutableWifi.asStateFlow()

    fun update(status: StreamingStatus) {
        mutableStatus.value = status
    }

    fun updateWifi(status: WifiStatus) {
        mutableWifi.value = status
    }
}

/** Localized descriptions of the streaming state. */
object StatusText {

    fun main(context: Context, status: StreamingStatus): String = when (status) {
        StreamingStatus.Stopped -> context.getString(R.string.main_status_stopped)
        StreamingStatus.Listening -> context.getString(R.string.main_status_listening)
        is StreamingStatus.Connected ->
            context.getString(R.string.main_status_connected, status.clientName, transportName(context, status.transport))
        is StreamingStatus.Streaming -> context.getString(
            R.string.main_status_streaming,
            status.clientName,
            transportName(context, status.transport),
            summary(context, status.config),
        )
    }

    fun notification(context: Context, status: StreamingStatus): String = when (status) {
        StreamingStatus.Stopped, StreamingStatus.Listening -> context.getString(R.string.notification_listening)
        is StreamingStatus.Connected ->
            context.getString(R.string.notification_connected, status.clientName, transportName(context, status.transport))
        is StreamingStatus.Streaming -> context.getString(
            R.string.notification_streaming,
            summary(context, status.config),
            transportName(context, status.transport),
        )
    }

    /** What the main screen says about WiFi; the PIN is only shown on the phone's own screen. */
    fun wifi(context: Context, status: WifiStatus, pin: String): String = when (status) {
        WifiStatus.Disabled -> context.getString(R.string.main_wifi_disabled)
        WifiStatus.NoNetwork -> context.getString(R.string.main_wifi_no_network)
        is WifiStatus.Listening -> context.getString(R.string.main_wifi_listening, status.address, pin)
        is WifiStatus.Failed -> context.getString(R.string.main_wifi_failed, status.reason)
    }

    private fun transportName(context: Context, transport: Transport): String = context.getString(
        when (transport) {
            Transport.USB -> R.string.transport_usb
            Transport.WIFI -> R.string.transport_wifi
        },
    )

    private fun summary(context: Context, config: StreamConfig): String =
        context.getString(R.string.stream_summary, config.width, config.height, config.fps, codecName(config.codec))

    private fun codecName(codec: VideoCodec): String = when (codec) {
        VideoCodec.MJPEG -> "MJPEG"
        VideoCodec.H264 -> "H.264"
    }
}
