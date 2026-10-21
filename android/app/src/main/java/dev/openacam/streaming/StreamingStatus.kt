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
    data class Connected(val clientName: String) : StreamingStatus
    data class Streaming(val clientName: String, val config: StreamConfig) : StreamingStatus
}

/** Process-wide streaming status, written by the service and observed by the UI. */
object StreamingState {
    private val mutableStatus = MutableStateFlow<StreamingStatus>(StreamingStatus.Stopped)
    val status: StateFlow<StreamingStatus> = mutableStatus.asStateFlow()

    fun update(status: StreamingStatus) {
        mutableStatus.value = status
    }
}

/** Localized descriptions of a [StreamingStatus]. */
object StatusText {

    fun main(context: Context, status: StreamingStatus): String = when (status) {
        StreamingStatus.Stopped -> context.getString(R.string.main_status_stopped)
        StreamingStatus.Listening -> context.getString(R.string.main_status_listening)
        is StreamingStatus.Connected -> context.getString(R.string.main_status_connected, status.clientName)
        is StreamingStatus.Streaming ->
            context.getString(R.string.main_status_streaming, status.clientName, summary(context, status.config))
    }

    fun notification(context: Context, status: StreamingStatus): String = when (status) {
        StreamingStatus.Stopped, StreamingStatus.Listening -> context.getString(R.string.notification_listening)
        is StreamingStatus.Connected -> context.getString(R.string.notification_connected, status.clientName)
        is StreamingStatus.Streaming -> context.getString(R.string.notification_streaming, summary(context, status.config))
    }

    private fun summary(context: Context, config: StreamConfig): String =
        context.getString(R.string.stream_summary, config.width, config.height, config.fps, codecName(config.codec))

    private fun codecName(codec: VideoCodec): String = when (codec) {
        VideoCodec.MJPEG -> "MJPEG"
        VideoCodec.H264 -> "H.264"
    }
}
