package dev.openacam.encoder

import android.graphics.ImageFormat
import android.graphics.Rect
import android.graphics.YuvImage
import android.media.ImageReader
import android.os.Handler
import android.view.Surface
import dev.openacam.protocol.EncodedFrame
import dev.openacam.protocol.FrameFlags
import java.io.ByteArrayOutputStream
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors
import java.util.concurrent.RejectedExecutionException
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicLong

/**
 * Compresses camera YUV frames to JPEG in software. The camera's own JPEG output is too slow on
 * many phones (13-26 fps on the Huawei Y9s), so frames are compressed by [WORKER_COUNT] threads.
 * When every worker is busy the newest frame is dropped: latency matters more than completeness.
 */
class MjpegEncoder(
    private val width: Int,
    private val height: Int,
    private val quality: Int,
    private val sink: (EncodedFrame) -> Unit,
    private val onError: (String) -> Unit,
) {
    private val reader = ImageReader.newInstance(width, height, ImageFormat.YUV_420_888, MAX_IMAGES)
    private val freeBuffers = ArrayBlockingQueue<ByteArray>(WORKER_COUNT + 1)
    private val lastSentPtsUs = AtomicLong(Long.MIN_VALUE)
    private val outputStream = ThreadLocal.withInitial { ByteArrayOutputStream(INITIAL_JPEG_CAPACITY) }
    private var workers: ExecutorService? = null
    @Volatile private var running = false

    val surface: Surface get() = reader.surface

    /** Image callbacks run on [handler]. */
    fun start(handler: Handler) {
        repeat(WORKER_COUNT + 1) { freeBuffers.add(ByteArray(width * height * 3 / 2)) }
        workers = Executors.newFixedThreadPool(WORKER_COUNT) { Thread(it, "MjpegEncoder") }
        running = true
        reader.setOnImageAvailableListener({ onImageAvailable(it) }, handler)
    }

    fun stop() {
        running = false
        reader.setOnImageAvailableListener(null, null)
        workers?.let {
            it.shutdown()
            it.awaitTermination(STOP_TIMEOUT_MS, TimeUnit.MILLISECONDS)
        }
        reader.close()
    }

    private fun onImageAvailable(reader: ImageReader) {
        val image = try {
            reader.acquireLatestImage()
        } catch (_: IllegalStateException) {
            null
        } ?: return
        image.use {
            if (!running) return
            val nv21 = freeBuffers.poll() ?: return
            YuvConverter.toNv21(it, nv21)
            val ptsUs = it.timestamp / 1_000
            try {
                workers?.execute { compress(nv21, ptsUs) } ?: freeBuffers.offer(nv21)
            } catch (_: RejectedExecutionException) {
                // stop() shut the workers down while this frame was being converted.
                freeBuffers.offer(nv21)
            }
        }
    }

    private fun compress(nv21: ByteArray, ptsUs: Long) {
        try {
            if (!running) return
            val out = outputStream.get()!!
            out.reset()
            YuvImage(nv21, ImageFormat.NV21, width, height, null).compressToJpeg(Rect(0, 0, width, height), quality, out)
            // Two workers can finish out of order; an older frame arriving late is dropped.
            if (advanceTo(ptsUs)) sink(EncodedFrame(ptsUs, FrameFlags.KEYFRAME, out.toByteArray()))
        } catch (e: Exception) {
            if (running) onError("JPEG compression failed: ${e.message}")
        } finally {
            freeBuffers.offer(nv21)
        }
    }

    private fun advanceTo(ptsUs: Long): Boolean {
        while (true) {
            val last = lastSentPtsUs.get()
            if (ptsUs <= last) return false
            if (lastSentPtsUs.compareAndSet(last, ptsUs)) return true
        }
    }

    private companion object {
        const val WORKER_COUNT = 2
        const val MAX_IMAGES = 4
        const val INITIAL_JPEG_CAPACITY = 512 * 1024
        const val STOP_TIMEOUT_MS = 1_000L
    }
}
