package dev.openacam.encoder

import android.media.Image
import java.nio.ByteBuffer

/** Converts YUV_420_888 camera images to NV21 (Y plane followed by interleaved V/U), as YuvImage expects. */
object YuvConverter {

    fun toNv21(image: Image, out: ByteArray) {
        val width = image.width
        val height = image.height
        val (yPlane, uPlane, vPlane) = image.planes

        copyLuma(yPlane.buffer.duplicate(), yPlane.rowStride, width, height, out)

        val offset = width * height
        val interleaved = uPlane.pixelStride == 2 && vPlane.pixelStride == 2 && uPlane.rowStride == vPlane.rowStride
        if (interleaved && sharesNv21Memory(uPlane.buffer, vPlane.buffer)) {
            copyInterleavedChroma(vPlane.buffer.duplicate(), uPlane.buffer, vPlane.rowStride, width, height, out, offset)
        } else {
            copyChromaPixelByPixel(image, width, height, out, offset)
        }
    }

    private fun copyLuma(buffer: ByteBuffer, rowStride: Int, width: Int, height: Int, out: ByteArray) {
        if (rowStride == width) {
            buffer.position(0)
            buffer.get(out, 0, width * height)
            return
        }
        for (row in 0 until height) {
            buffer.position(row * rowStride)
            buffer.get(out, row * width, width)
        }
    }

    /**
     * Fast path: most HALs store chroma as one VUVU... block exposed through two overlapping planes,
     * so the V plane already holds NV21 rows. Its last row is one byte short (the final U).
     */
    private fun copyInterleavedChroma(
        vBuffer: ByteBuffer,
        uBuffer: ByteBuffer,
        rowStride: Int,
        width: Int,
        height: Int,
        out: ByteArray,
        offset: Int,
    ) {
        var position = offset
        for (row in 0 until height / 2) {
            val start = row * rowStride
            val count = minOf(width, vBuffer.limit() - start)
            vBuffer.position(start)
            vBuffer.get(out, position, count)
            if (count < width) out[position + width - 1] = uBuffer.get(start + width - 2)
            position += width
        }
    }

    private fun copyChromaPixelByPixel(image: Image, width: Int, height: Int, out: ByteArray, offset: Int) {
        val uPlane = image.planes[1]
        val vPlane = image.planes[2]
        val uBuffer = uPlane.buffer
        val vBuffer = vPlane.buffer
        var position = offset
        for (row in 0 until height / 2) {
            for (col in 0 until width / 2) {
                out[position++] = vBuffer.get(row * vPlane.rowStride + col * vPlane.pixelStride)
                out[position++] = uBuffer.get(row * uPlane.rowStride + col * uPlane.pixelStride)
            }
        }
    }

    /** Detects the overlapping layout by writing through the V plane and reading through the U plane. */
    private fun sharesNv21Memory(uBuffer: ByteBuffer, vBuffer: ByteBuffer): Boolean {
        if (vBuffer.capacity() < 2 || uBuffer.capacity() < 1) return false
        return try {
            val saved = vBuffer.get(1)
            val probe = saved.toInt().inv().toByte()
            vBuffer.put(1, probe)
            val shared = uBuffer.get(0) == probe
            vBuffer.put(1, saved)
            shared
        } catch (_: java.nio.ReadOnlyBufferException) {
            false
        }
    }
}
