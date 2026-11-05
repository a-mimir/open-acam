package dev.openacam.streaming

import android.view.Surface
import dev.openacam.camera.VideoSize
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/** What the phone screen needs to show the stream's camera. [size] is null when the stream cannot feed a preview. */
data class PreviewInfo(val size: VideoSize?, val sensorOrientation: Int, val front: Boolean)

/**
 * A preview surface handed over by the screen. The camera may still write into it after the screen let go,
 * so [onUnused] runs once neither of them uses it, and only then may the surface be released.
 */
class PreviewTarget(val surface: Surface, val size: VideoSize, private val onUnused: () -> Unit) {
    private var inUse = false
    private var detached = false
    private var finished = false

    /** The camera starts writing into the surface. False once the screen has let go. */
    @Synchronized
    fun acquire(): Boolean {
        if (detached) return false
        inUse = true
        return true
    }

    /** The camera no longer writes into the surface. */
    @Synchronized
    fun unuse() {
        inUse = false
        if (detached) finish()
    }

    @Synchronized
    fun detach() {
        detached = true
        if (!inUse) finish()
    }

    private fun finish() {
        if (finished) return
        finished = true
        onUnused()
    }
}

/** Connects the preview view of the main screen with the running stream (screen mode "preview"). */
object PhonePreview {
    private val mutableTarget = MutableStateFlow<PreviewTarget?>(null)
    private val mutableInfo = MutableStateFlow<PreviewInfo?>(null)

    /** The surface the screen offers; the stream adds it to the camera session. */
    val target: StateFlow<PreviewTarget?> = mutableTarget.asStateFlow()

    /** Set while streaming. */
    val info: StateFlow<PreviewInfo?> = mutableInfo.asStateFlow()

    fun attach(target: PreviewTarget) {
        mutableTarget.value?.detach()
        mutableTarget.value = target
    }

    fun detach(target: PreviewTarget) {
        mutableTarget.compareAndSet(target, null)
        target.detach()
    }

    fun publish(info: PreviewInfo?) {
        mutableInfo.value = info
    }
}
