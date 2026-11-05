package dev.openacam.protocol

import java.io.DataInputStream
import java.io.DataOutputStream
import org.json.JSONObject

class Message(val type: Int, val flags: Int, val payload: ByteArray) {

    fun json(): JSONObject = JSONObject(String(payload, Charsets.UTF_8))

    companion object {
        fun json(type: Int, json: JSONObject): Message = Message(type, 0, json.toString().toByteArray(Charsets.UTF_8))

        fun empty(type: Int): Message = json(type, JSONObject())

        fun error(code: String, message: String): Message =
            json(MessageType.ERROR, JSONObject().put("code", code).put("message", message))
    }
}

/** A compressed video frame produced by an encoder. */
class EncodedFrame(val ptsUs: Long, val flags: Int, val data: ByteArray) {
    val isKeyframe: Boolean get() = flags and FrameFlags.KEYFRAME != 0
    val isCodecConfig: Boolean get() = flags and FrameFlags.CODEC_CONFIG != 0
}

/** Reads and writes framed messages: 8-byte big-endian header followed by the payload. */
object MessageCodec {

    fun read(input: DataInputStream): Message {
        val type = input.readUnsignedByte()
        val flags = input.readUnsignedByte()
        input.readUnsignedShort() // reserved
        val length = input.readInt()
        if (length < 0 || length > Protocol.MAX_PAYLOAD) throw ProtocolException("Invalid payload length $length")
        val payload = ByteArray(length)
        input.readFully(payload)
        return Message(type, flags, payload)
    }

    fun write(output: DataOutputStream, message: Message) {
        writeHeader(output, message.type, message.flags, message.payload.size)
        output.write(message.payload)
    }

    /** Writes a VIDEO_FRAME without copying the frame data into a new payload array. */
    fun writeVideoFrame(output: DataOutputStream, frame: EncodedFrame) {
        writeHeader(output, MessageType.VIDEO_FRAME, frame.flags, Long.SIZE_BYTES + frame.data.size)
        output.writeLong(frame.ptsUs)
        output.write(frame.data)
    }

    /** Writes an AUDIO_FRAME: the timestamp, then the PCM samples as they are (little-endian). */
    fun writeAudioFrame(output: DataOutputStream, ptsUs: Long, data: ByteArray) {
        writeHeader(output, MessageType.AUDIO_FRAME, 0, Long.SIZE_BYTES + data.size)
        output.writeLong(ptsUs)
        output.write(data)
    }

    private fun writeHeader(output: DataOutputStream, type: Int, flags: Int, length: Int) {
        if (length > Protocol.MAX_PAYLOAD) throw ProtocolException("Payload too large: $length")
        output.writeByte(type)
        output.writeByte(flags)
        output.writeShort(0)
        output.writeInt(length)
    }
}
