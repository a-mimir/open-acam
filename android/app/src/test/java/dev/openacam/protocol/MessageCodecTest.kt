package dev.openacam.protocol

import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.nio.ByteBuffer
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Test

class MessageCodecTest {

    @Test
    fun controlMessageRoundTrip() {
        val payload = """{"a":1}""".toByteArray()
        val raw = write { MessageCodec.write(it, Message(MessageType.HELLO, 0, payload)) }

        assertArrayEquals(byteArrayOf(0x01, 0, 0, 0, 0, 0, 0, 7), raw.copyOfRange(0, Protocol.HEADER_SIZE))
        val read = MessageCodec.read(DataInputStream(ByteArrayInputStream(raw)))
        assertEquals(MessageType.HELLO, read.type)
        assertEquals(0, read.flags)
        assertArrayEquals(payload, read.payload)
    }

    @Test
    fun videoFramePrefixesPresentationTime() {
        val frame = EncodedFrame(0x0102030405060708L, FrameFlags.KEYFRAME, byteArrayOf(9, 10))
        val raw = write { MessageCodec.writeVideoFrame(it, frame) }

        val read = MessageCodec.read(DataInputStream(ByteArrayInputStream(raw)))
        assertEquals(MessageType.VIDEO_FRAME, read.type)
        assertEquals(FrameFlags.KEYFRAME, read.flags)
        assertEquals(10, read.payload.size)
        assertEquals(0x0102030405060708L, ByteBuffer.wrap(read.payload).long)
        assertArrayEquals(byteArrayOf(9, 10), read.payload.copyOfRange(8, 10))
    }

    @Test(expected = ProtocolException::class)
    fun rejectsOversizedPayload() {
        val header = ByteBuffer.allocate(Protocol.HEADER_SIZE)
            .put(MessageType.VIDEO_FRAME.toByte())
            .put(0)
            .putShort(0)
            .putInt(Protocol.MAX_PAYLOAD + 1)
            .array()
        MessageCodec.read(DataInputStream(ByteArrayInputStream(header)))
    }

    private fun write(block: (DataOutputStream) -> Unit): ByteArray {
        val bytes = ByteArrayOutputStream()
        DataOutputStream(bytes).use(block)
        return bytes.toByteArray()
    }
}
