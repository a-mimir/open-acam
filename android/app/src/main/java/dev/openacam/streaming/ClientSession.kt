package dev.openacam.streaming

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.os.SystemClock
import android.util.Log
import androidx.core.content.ContextCompat
import dev.openacam.BuildConfig
import dev.openacam.camera.CameraCatalog
import dev.openacam.camera.CameraControls
import dev.openacam.camera.ControlCapabilities
import dev.openacam.camera.StreamPlanner
import dev.openacam.protocol.ErrorCode
import dev.openacam.protocol.Hello
import dev.openacam.protocol.InvalidConfigException
import dev.openacam.protocol.Message
import dev.openacam.protocol.MessageCodec
import dev.openacam.protocol.MessageType
import dev.openacam.protocol.Protocol
import dev.openacam.protocol.StreamConfig
import dev.openacam.protocol.VideoCodec
import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import kotlin.concurrent.thread
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import org.json.JSONException
import org.json.JSONObject

/**
 * One connected PC. A reader thread feeds [inbox], which a single coroutine handles in order;
 * a writer thread drains [outbox]. See docs/protocol.md for the message flow.
 */
class ClientSession(
    private val context: Context,
    private val connection: ClientConnection,
    private val catalog: CameraCatalog,
    private val pairing: PairingManager,
    private val scope: CoroutineScope,
    private val onStatus: (StreamingStatus) -> Unit,
    private val onClosed: (ClientSession) -> Unit,
) {
    private val input = DataInputStream(BufferedInputStream(connection.input, INPUT_BUFFER_SIZE))
    private val output = DataOutputStream(BufferedOutputStream(connection.output, OUTPUT_BUFFER_SIZE))
    private val outbox = Outbox(MAX_QUEUED_FRAMES)
    private val inbox = Channel<Message>(Channel.UNLIMITED)
    private val pipeline = StreamPipeline(context, catalog, outbox::sendVideo, ::onPipelineFailure)
    private val audio = AudioCapture(outbox::sendAudio, ::onAudioFailure)
    private val closed = AtomicBoolean(false)
    private val finished = CountDownLatch(1)

    @Volatile private var lastReceivedMs = SystemClock.elapsedRealtime()
    @Volatile private var clientName: String? = null
    @Volatile private var controls = CameraControls()
    /** Controls the running stream honors; null while not streaming. */
    @Volatile private var streamControls: ControlCapabilities? = null
    private var previewJob: Job? = null

    val transport: Transport get() = connection.transport

    /** True once [close] has started; the camera may still be shutting down. */
    val isClosing: Boolean get() = closed.get()

    fun start() {
        outbox.onKeyframeNeeded = pipeline::requestKeyframe
        thread(name = "SessionWriter") { writeLoop() }
        thread(name = "SessionReader") { readLoop() }
        scope.launch {
            for (message in inbox) handleSafely(message)
        }
        scope.launch { keepAlive() }
        previewJob = scope.launch { PhonePreview.target.collect { pipeline.setPreview(it) } }
    }

    fun close() {
        if (!closed.compareAndSet(false, true)) return
        previewJob?.cancel()
        outbox.close()
        inbox.close()
        connection.close()
        scope.launch(NonCancellable) {
            stopAudio()
            pipeline.stop()
            pipeline.release()
            onClosed(this@ClientSession)
            finished.countDown()
        }
    }

    /** Blocks until the camera and encoder are released, or [timeoutMs] passes. */
    fun awaitFinished(timeoutMs: Long) {
        finished.await(timeoutMs, TimeUnit.MILLISECONDS)
    }

    private fun readLoop() {
        try {
            while (!closed.get()) {
                val message = MessageCodec.read(input)
                lastReceivedMs = SystemClock.elapsedRealtime()
                inbox.trySend(message)
            }
        } catch (e: Exception) {
            if (!closed.get()) Log.i(TAG, "PC disconnected: ${e.message}")
        } finally {
            close()
        }
    }

    private fun writeLoop() {
        try {
            while (true) {
                when (val item = outbox.take() ?: break) {
                    is Outbox.Item.Control -> MessageCodec.write(output, item.message)
                    is Outbox.Item.Video -> MessageCodec.writeVideoFrame(output, item.frame)
                    is Outbox.Item.Audio -> MessageCodec.writeAudioFrame(output, item.frame.ptsUs, item.frame.data)
                }
                output.flush()
            }
        } catch (e: Exception) {
            if (!closed.get()) Log.i(TAG, "Write failed: ${e.message}")
        } finally {
            close()
        }
    }

    private suspend fun keepAlive() {
        while (!closed.get()) {
            delay(Protocol.PING_INTERVAL_MS)
            if (SystemClock.elapsedRealtime() - lastReceivedMs > Protocol.TIMEOUT_MS) {
                Log.i(TAG, "PC timed out")
                close()
                return
            }
            outbox.sendControl(Message.json(MessageType.PING, JSONObject().put("t", SystemClock.elapsedRealtime())))
        }
    }

    private suspend fun handleSafely(message: Message) {
        try {
            handle(message)
        } catch (e: CancellationException) {
            throw e
        } catch (e: JSONException) {
            sendError(ErrorCode.INVALID_CONFIG, "Malformed JSON: ${e.message}")
        } catch (e: Exception) {
            Log.e(TAG, "Failed to handle message type ${message.type}", e)
            sendError(ErrorCode.INTERNAL, e.message ?: e.javaClass.simpleName)
        }
    }

    private suspend fun handle(message: Message) {
        val name = clientName
        if (name == null) {
            if (message.type == MessageType.HELLO) hello(message) else fail(ErrorCode.INTERNAL, "Expected HELLO first")
            return
        }
        when (message.type) {
            MessageType.GET_CAPABILITIES ->
                outbox.sendControl(Message.json(MessageType.CAPABILITIES, catalog.toCapabilitiesJson()))
            MessageType.START_STREAM -> startStream(message, name)
            MessageType.STOP_STREAM -> {
                streamControls = null
                outbox.disableVideo()
                pipeline.stop()
                onStatus(StreamingStatus.Connected(name, transport))
            }
            MessageType.SET_CONTROLS -> setControls(message)
            MessageType.START_AUDIO -> startAudio(message)
            MessageType.STOP_AUDIO -> stopAudio()
            MessageType.REQUEST_KEYFRAME -> pipeline.requestKeyframe()
            MessageType.PING -> outbox.sendControl(Message(MessageType.PONG, 0, message.payload))
            // PONG only refreshes lastReceivedMs; unknown types are ignored for forward compatibility.
            else -> Unit
        }
    }

    private fun hello(message: Message) {
        val hello = Hello.parse(message.json())
        if (hello.protocolVersion != Protocol.VERSION) {
            fail(
                ErrorCode.UNSUPPORTED_VERSION,
                "The PC speaks protocol ${hello.protocolVersion}, this phone speaks ${Protocol.VERSION}",
            )
            return
        }
        var pairingToken: String? = null
        if (connection.requiresPairing) {
            when (val result = pairing.authenticate(hello.pin, hello.token)) {
                PairingResult.PinRequired -> {
                    fail(ErrorCode.PIN_REQUIRED, "Enter the PIN shown on the phone")
                    return
                }
                PairingResult.InvalidPin -> {
                    fail(ErrorCode.INVALID_PIN, "Wrong PIN")
                    return
                }
                is PairingResult.Accepted -> pairingToken = result.newToken
            }
        }
        clientName = hello.clientName
        val ack = JSONObject()
            .put("protocolVersion", Protocol.VERSION)
            .put("appVersion", BuildConfig.VERSION_NAME)
            .put("manufacturer", Build.MANUFACTURER)
            .put("model", Build.MODEL)
            .put("androidSdk", Build.VERSION.SDK_INT)
            .put("phoneId", PhoneIdentity.id(context))
        if (pairingToken != null) ack.put("pairingToken", pairingToken)
        outbox.sendControl(Message.json(MessageType.HELLO_ACK, ack))
        Log.i(TAG, "${hello.clientName} connected over $transport${if (pairingToken != null) " (newly paired)" else ""}")
        onStatus(StreamingStatus.Connected(hello.clientName, transport))
    }

    private suspend fun startStream(message: Message, name: String) {
        val json = message.json()
        val plan = try {
            StreamPlanner.plan(StreamConfig.parse(json), catalog)
        } catch (e: InvalidConfigException) {
            sendError(ErrorCode.INVALID_CONFIG, e.message.orEmpty())
            return
        }
        val config = plan.config
        val available = plan.camera.controls.forStream(plan.sessionKind, config.fps)
        val initial = CameraControls().update(json.optJSONObject("controls") ?: JSONObject(), available, measured = null)
        streamControls = null
        // Frames produced before STREAM_STARTED and VIDEO_CONFIG are queued must not reach the PC.
        outbox.disableVideo()
        try {
            pipeline.start(plan, initial, available)
        } catch (e: PipelineException) {
            sendError(e.code, e.message.orEmpty())
            onStatus(StreamingStatus.Connected(name, transport))
            return
        }
        outbox.sendControl(Message.json(MessageType.STREAM_STARTED, config.toJson()))
        val videoConfig = JSONObject()
            .put("codec", config.codec.wireName)
            .put("width", config.width)
            .put("height", config.height)
            .put("fps", config.fps)
            .put("rotation", 0)
        outbox.sendControl(Message.json(MessageType.VIDEO_CONFIG, videoConfig))
        controls = initial
        streamControls = available
        sendControlsState()
        outbox.enableVideo(interFrameCodec = config.codec == VideoCodec.H264)
        pipeline.requestKeyframe()
        Log.i(TAG, "Streaming ${config.toJson()} (${plan.sessionKind}, range ${plan.fpsRange}, cap ${plan.encoderFpsCap})")
        onStatus(StreamingStatus.Streaming(name, config, transport))
    }

    private suspend fun setControls(message: Message) {
        val available = streamControls
        if (available == null) {
            sendError(ErrorCode.INVALID_CONFIG, "No stream is running")
            return
        }
        val updated = controls.update(message.json(), available, pipeline.measured)
        if (pipeline.setControls(updated, available)) {
            controls = updated
            Log.i(TAG, "Controls ${updated.toJson()}")
        }
        sendControlsState()
    }

    private fun startAudio(message: Message) {
        if (ContextCompat.checkSelfPermission(context, Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            sendError(ErrorCode.MICROPHONE_DENIED, "The app has no microphone permission")
            return
        }
        val noiseSuppression = message.json().optBoolean("noiseSuppression", true)
        // Frames recorded before AUDIO_CONFIG is queued must not reach the PC.
        outbox.disableAudio()
        val format = try {
            audio.start(noiseSuppression)
        } catch (e: Exception) {
            StreamingState.updateMicrophone(false)
            sendError(ErrorCode.AUDIO_ERROR, e.message ?: e.javaClass.simpleName)
            return
        }
        val config = JSONObject()
            .put("codec", "pcm_s16le")
            .put("sampleRate", format.sampleRate)
            .put("channels", format.channels)
            .put("noiseSuppression", format.noiseSuppression)
        outbox.sendControl(Message.json(MessageType.AUDIO_CONFIG, config))
        outbox.enableAudio()
        StreamingState.updateMicrophone(true)
    }

    private fun stopAudio() {
        outbox.disableAudio()
        audio.stop()
        StreamingState.updateMicrophone(false)
    }

    private fun onAudioFailure(message: String) {
        Log.w(TAG, "Audio failed: $message")
        sendError(ErrorCode.AUDIO_ERROR, message)
        scope.launch { stopAudio() }
    }

    private fun sendControlsState() {
        val available = streamControls ?: return
        val state = JSONObject()
            .put("available", available.toJson())
            .put("values", controls.toJson())
        pipeline.measured?.let { state.put("measured", it.toJson()) }
        outbox.sendControl(Message.json(MessageType.CONTROLS_STATE, state))
    }

    private fun onPipelineFailure(code: String, message: String) {
        Log.w(TAG, "Stream failed: $message")
        streamControls = null
        sendError(code, message)
        scope.launch {
            outbox.disableVideo()
            pipeline.stop()
            clientName?.let { onStatus(StreamingStatus.Connected(it, transport)) }
        }
    }

    private fun sendError(code: String, message: String) {
        outbox.sendControl(Message.error(code, message))
    }

    /** Sends an error, then closes once it has been written. */
    private fun fail(code: String, message: String) {
        sendError(code, message)
        outbox.closeAfterDrain()
    }

    private companion object {
        const val TAG = "ClientSession"
        const val MAX_QUEUED_FRAMES = 2
        const val INPUT_BUFFER_SIZE = 16 * 1024
        const val OUTPUT_BUFFER_SIZE = 256 * 1024
    }
}
