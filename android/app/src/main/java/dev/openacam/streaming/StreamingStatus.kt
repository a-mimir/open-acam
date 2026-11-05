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
    private val mutableMicrophone = MutableStateFlow(false)
    val status: StateFlow<StreamingStatus> = mutableStatus.asStateFlow()
    val wifi: StateFlow<WifiStatus> = mutableWifi.asStateFlow()

    /** True while the PC records the phone's microphone. */
    val microphone: StateFlow<Boolean> = mutableMicrophone.asStateFlow()

    fun update(status: StreamingStatus) {
        mutableStatus.value = status
    }

    fun updateWifi(status: WifiStatus) {
        mutableWifi.value = status
    }

    fun updateMicrophone(on: Boolean) {
        mutableMicrophone.value = on
    }
}

/** Localized descriptions of the streaming state. */
object StatusText {

    /** The heading of the main screen's status card. */
    fun title(context: Context, status: StreamingStatus): String = when (status) {
        StreamingStatus.Stopped -> context.getString(R.string.main_title_stopped)
        StreamingStatus.Listening -> context.getString(R.string.main_title_listening)
        is StreamingStatus.Connected -> context.getString(R.string.main_title_connected, status.clientName)
        is StreamingStatus.Streaming -> context.getString(R.string.main_title_streaming, status.clientName)
    }

    /** The line under [title]. */
    fun body(context: Context, status: StreamingStatus): String = when (status) {
        StreamingStatus.Stopped -> context.getString(R.string.main_body_stopped)
        StreamingStatus.Listening -> context.getString(R.string.main_body_listening)
        is StreamingStatus.Connected -> context.getString(R.string.main_body_connected, transportName(context, status.transport))
        is StreamingStatus.Streaming ->
            context.getString(R.string.main_body_streaming, summary(context, status.config), transportName(context, status.transport))
    }

    fun notification(context: Context, status: StreamingStatus, microphone: Boolean): String {
        val text = when (status) {
            StreamingStatus.Stopped, StreamingStatus.Listening -> context.getString(R.string.notification_listening)
            is StreamingStatus.Connected ->
                context.getString(R.string.notification_connected, status.clientName, transportName(context, status.transport))
            is StreamingStatus.Streaming -> context.getString(
                R.string.notification_streaming,
                summary(context, status.config),
                transportName(context, status.transport),
            )
        }
        return if (microphone) context.getString(R.string.notification_with_microphone, text) else text
    }

    /** Why the main screen shows no WiFi address and PIN; null while listening. */
    fun wifiProblem(context: Context, status: WifiStatus): String? = when (status) {
        WifiStatus.Disabled -> context.getString(R.string.main_wifi_disabled)
        WifiStatus.NoNetwork -> context.getString(R.string.main_wifi_no_network)
        is WifiStatus.Listening -> null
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
