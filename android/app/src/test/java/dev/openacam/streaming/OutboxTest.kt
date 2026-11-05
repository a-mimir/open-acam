package dev.openacam.streaming

import dev.openacam.protocol.EncodedFrame
import dev.openacam.protocol.FrameFlags
import dev.openacam.protocol.Message
import dev.openacam.protocol.MessageType
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class OutboxTest {

    private val outbox = Outbox(maxQueuedFrames = 2)

    @Test
    fun controlMessagesGoFirst() {
        outbox.enableVideo(interFrameCodec = false)
        outbox.sendVideo(frame(1, keyframe = true))
        outbox.sendControl(Message.empty(MessageType.PING))

        assertTrue(outbox.take() is Outbox.Item.Control)
        assertEquals(1L, nextVideoPts())
    }

    @Test
    fun mjpegOverflowDropsTheOldestFrame() {
        outbox.enableVideo(interFrameCodec = false)
        (1L..3L).forEach { outbox.sendVideo(frame(it, keyframe = true)) }

        assertEquals(2L, nextVideoPts())
        assertEquals(3L, nextVideoPts())
        assertEquals(1L, outbox.droppedFrames)
    }

    @Test
    fun h264OverflowWaitsForTheNextKeyframe() {
        var keyframeRequests = 0
        outbox.onKeyframeNeeded = { keyframeRequests++ }
        outbox.enableVideo(interFrameCodec = true)

        outbox.sendVideo(frame(1, keyframe = true))
        outbox.sendVideo(frame(2))
        outbox.sendVideo(frame(3)) // overflow: 1 and 2 are dropped, 3 cannot be decoded without them
        outbox.sendVideo(frame(4))
        outbox.sendVideo(frame(5, keyframe = true))

        assertEquals(1, keyframeRequests)
        assertEquals(5L, nextVideoPts())
        assertEquals(4L, outbox.droppedFrames)
    }

    @Test
    fun h264StartsAtAKeyframe() {
        outbox.enableVideo(interFrameCodec = true)
        outbox.sendVideo(frame(1))
        outbox.sendVideo(frame(2, keyframe = true))

        assertEquals(2L, nextVideoPts())
    }

    @Test
    fun framesAreIgnoredWhileVideoIsDisabled() {
        outbox.sendVideo(frame(1, keyframe = true))
        outbox.closeAfterDrain()

        assertNull(outbox.take())
    }

    @Test
    fun closeAfterDrainDeliversQueuedControlMessages() {
        outbox.sendControl(Message.error("busy", "test"))
        outbox.closeAfterDrain()
        outbox.sendControl(Message.empty(MessageType.PING))

        assertTrue(outbox.take() is Outbox.Item.Control)
        assertNull(outbox.take())
    }

    @Test
    fun audioGoesAfterControlAndBeforeVideo() {
        outbox.enableVideo(interFrameCodec = false)
        outbox.enableAudio()
        outbox.sendVideo(frame(1, keyframe = true))
        outbox.sendAudio(AudioFrame(2, ByteArray(960)))
        outbox.sendControl(Message.empty(MessageType.PING))

        assertTrue(outbox.take() is Outbox.Item.Control)
        assertEquals(2L, (outbox.take() as Outbox.Item.Audio).frame.ptsUs)
        assertEquals(1L, nextVideoPts())
    }

    @Test
    fun audioIsIgnoredUntilEnabled() {
        outbox.sendAudio(AudioFrame(1, ByteArray(1)))
        outbox.enableAudio()
        outbox.sendAudio(AudioFrame(2, ByteArray(1)))

        assertEquals(2L, (outbox.take() as Outbox.Item.Audio).frame.ptsUs)
    }

    @Test
    fun audioOverflowKeepsTheNewestFrames() {
        val small = Outbox(maxQueuedFrames = 2, maxQueuedAudio = 3)
        small.enableAudio()
        (1L..5L).forEach { small.sendAudio(AudioFrame(it, ByteArray(1))) }

        assertEquals(listOf(3L, 4L, 5L), List(3) { (small.take() as Outbox.Item.Audio).frame.ptsUs })
    }

    private fun frame(ptsUs: Long, keyframe: Boolean = false) =
        EncodedFrame(ptsUs, if (keyframe) FrameFlags.KEYFRAME else 0, ByteArray(1))

    private fun nextVideoPts(): Long = (outbox.take() as Outbox.Item.Video).frame.ptsUs
}
