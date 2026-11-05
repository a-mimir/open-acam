package dev.openacam.streaming

import android.annotation.SuppressLint
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import android.media.audiofx.AudioEffect
import android.media.audiofx.NoiseSuppressor
import android.os.Process
import android.os.SystemClock
import android.util.Log
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.concurrent.thread

/** 10 ms of signed 16-bit little-endian PCM (docs/protocol.md "Audio"). */
class AudioFrame(val ptsUs: Long, val data: ByteArray)

data class AudioFormatInfo(val sampleRate: Int, val channels: Int, val noiseSuppression: Boolean)

/** Records the microphone on its own thread and hands out [AudioFrame]s to [sink]. */
class AudioCapture(
    private val sink: (AudioFrame) -> Unit,
    /** Called from the capture thread when recording breaks. */
    private val onFailure: (String) -> Unit,
) {
    @Volatile private var running = false
    private var record: AudioRecord? = null
    private var worker: Thread? = null
    private val effects = mutableListOf<AudioEffect>()

    /**
     * Starts recording, replacing any running capture. Callers check the RECORD_AUDIO permission.
     * @throws IllegalStateException when the microphone cannot be opened.
     */
    @SuppressLint("MissingPermission")
    @Synchronized
    fun start(noiseSuppression: Boolean): AudioFormatInfo {
        stop()
        // VOICE_COMMUNICATION runs the phone's call processing; CAMCORDER is the plain microphone tuned for video.
        val source = if (noiseSuppression) MediaRecorder.AudioSource.VOICE_COMMUNICATION else MediaRecorder.AudioSource.CAMCORDER
        val minBuffer = AudioRecord.getMinBufferSize(SAMPLE_RATE, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT)
        check(minBuffer > 0) { "$SAMPLE_RATE Hz mono capture is not supported ($minBuffer)" }
        val recorder = AudioRecord(
            source,
            SAMPLE_RATE,
            AudioFormat.CHANNEL_IN_MONO,
            AudioFormat.ENCODING_PCM_16BIT,
            maxOf(minBuffer, FRAME_BYTES * BUFFERED_FRAMES),
        )
        if (recorder.state != AudioRecord.STATE_INITIALIZED) {
            recorder.release()
            throw IllegalStateException("The microphone could not be opened")
        }
        if (noiseSuppression && NoiseSuppressor.isAvailable()) {
            NoiseSuppressor.create(recorder.audioSessionId)?.let {
                it.enabled = true
                effects += it
            }
        }
        recorder.startRecording()
        if (recorder.recordingState != AudioRecord.RECORDSTATE_RECORDING) {
            releaseEffects()
            recorder.release()
            throw IllegalStateException("The microphone is in use by another app")
        }
        record = recorder
        running = true
        worker = thread(name = "AudioCapture") { captureLoop(recorder) }
        Log.i(TAG, "Recording ${SAMPLE_RATE} Hz mono, source $source, ${effects.size} effect(s)")
        return AudioFormatInfo(SAMPLE_RATE, CHANNELS, noiseSuppression)
    }

    @Synchronized
    fun stop() {
        if (record == null) return
        running = false
        // stop() makes a blocked read() return.
        runCatching { record?.stop() }
        worker?.join(JOIN_TIMEOUT_MS)
        worker = null
        releaseEffects()
        record?.release()
        record = null
    }

    private fun captureLoop(recorder: AudioRecord) {
        Process.setThreadPriority(Process.THREAD_PRIORITY_URGENT_AUDIO)
        val samples = ShortArray(FRAME_SAMPLES)
        while (running) {
            var filled = 0
            while (filled < FRAME_SAMPLES) {
                val read = recorder.read(samples, filled, FRAME_SAMPLES - filled)
                if (!running) return
                if (read < 0) {
                    onFailure("AudioRecord.read failed with $read")
                    return
                }
                filled += read
            }
            val bytes = ByteBuffer.allocate(FRAME_BYTES).order(ByteOrder.LITTLE_ENDIAN)
            bytes.asShortBuffer().put(samples)
            val endUs = SystemClock.elapsedRealtimeNanos() / 1_000
            sink(AudioFrame(endUs - FRAME_DURATION_US, bytes.array()))
        }
    }

    private fun releaseEffects() {
        effects.forEach { it.release() }
        effects.clear()
    }

    companion object {
        const val SAMPLE_RATE = 48_000
        const val CHANNELS = 1
        const val FRAME_DURATION_US = 10_000L
        const val FRAME_SAMPLES = SAMPLE_RATE / 100
        const val FRAME_BYTES = FRAME_SAMPLES * 2 * CHANNELS
        private const val BUFFERED_FRAMES = 8
        private const val JOIN_TIMEOUT_MS = 500L
        private const val TAG = "AudioCapture"
    }
}
