package dev.openacam.streaming

import dev.openacam.protocol.EncodedFrame
import dev.openacam.protocol.Message
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock

/**
 * Messages waiting to be written to the PC. Control messages always go first and are never dropped.
 * At most [maxQueuedFrames] video frames wait; on overflow:
 * - MJPEG drops the oldest frame (every frame stands alone);
 * - H.264 drops every queued frame and waits for the next keyframe, because later frames depend on
 *   the dropped ones. [onKeyframeNeeded] asks the encoder for that keyframe.
 */
class Outbox(private val maxQueuedFrames: Int) {

    sealed interface Item {
        class Control(val message: Message) : Item
        class Video(val frame: EncodedFrame) : Item
    }

    @Volatile var onKeyframeNeeded: () -> Unit = {}

    private val lock = ReentrantLock()
    private val available = lock.newCondition()
    private val control = ArrayDeque<Message>()
    private val video = ArrayDeque<EncodedFrame>()
    private var closed = false
    private var draining = false
    private var acceptVideo = false
    private var interFrameCodec = false
    private var waitingForKeyframe = false

    var droppedFrames = 0L
        private set

    fun sendControl(message: Message) {
        lock.withLock {
            if (closed || draining) return
            control.addLast(message)
            available.signal()
        }
    }

    fun sendVideo(frame: EncodedFrame) {
        val needKeyframe = lock.withLock { enqueueVideo(frame) }
        if (needKeyframe) onKeyframeNeeded()
    }

    /** Returns true when the encoder must produce a keyframe. Call with [lock] held. */
    private fun enqueueVideo(frame: EncodedFrame): Boolean {
        if (closed || draining || !acceptVideo) return false
        if (frame.isCodecConfig) {
            video.addLast(frame)
            available.signal()
            return false
        }
        if (waitingForKeyframe) {
            if (!frame.isKeyframe) {
                droppedFrames++
                return false
            }
            waitingForKeyframe = false
        }
        val queuedFrames = video.count { !it.isCodecConfig }
        if (queuedFrames >= maxQueuedFrames) {
            if (interFrameCodec) {
                droppedFrames += queuedFrames
                video.removeAll { !it.isCodecConfig }
                if (!frame.isKeyframe) {
                    droppedFrames++
                    waitingForKeyframe = true
                    return true
                }
            } else {
                video.removeFirst()
                droppedFrames++
            }
        }
        video.addLast(frame)
        available.signal()
        return false
    }

    /** Drops queued frames and ignores new ones until [enableVideo]. */
    fun disableVideo() {
        lock.withLock {
            acceptVideo = false
            video.clear()
        }
    }

    /** Starts accepting frames. Inter-frame codecs (H.264) wait for a keyframe first. */
    fun enableVideo(interFrameCodec: Boolean) {
        lock.withLock {
            this.interFrameCodec = interFrameCodec
            waitingForKeyframe = interFrameCodec
            acceptVideo = true
        }
    }

    /** Blocks until a message is available. Returns null once closed (or drained, see [closeAfterDrain]). */
    fun take(): Item? {
        lock.withLock {
            while (!closed && control.isEmpty() && video.isEmpty()) {
                if (draining) return null
                available.await()
            }
            if (closed) return null
            val message = control.removeFirstOrNull()
            return if (message != null) Item.Control(message) else Item.Video(video.removeFirst())
        }
    }

    /** Stops accepting messages; [take] returns what is already queued, then null. */
    fun closeAfterDrain() {
        lock.withLock {
            draining = true
            video.clear()
            available.signalAll()
        }
    }

    fun close() {
        lock.withLock {
            closed = true
            control.clear()
            video.clear()
            available.signalAll()
        }
    }
}
