package dev.openacam.streaming

import android.content.Context
import android.os.Build
import android.os.SystemClock
import android.util.Log
import dev.openacam.BuildConfig
import dev.openacam.camera.CameraCatalog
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
    private val closed = AtomicBoolean(false)
    private val finished = CountDownLatch(1)

    @Volatile private var lastReceivedMs = SystemClock.elapsedRealtime()
    @Volatile private var clientName: String? = null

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
    }

    fun close() {
        if (!closed.compareAndSet(false, true)) return
        outbox.close()
        inbox.close()
        connection.close()
        scope.launch(NonCancellable) {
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
                outbox.disableVideo()
                pipeline.stop()
                onStatus(StreamingStatus.Connected(name, transport))
            }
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
        val plan = try {
            StreamPlanner.plan(StreamConfig.parse(message.json()), catalog)
        } catch (e: InvalidConfigException) {
            sendError(ErrorCode.INVALID_CONFIG, e.message.orEmpty())
            return
        }
        val config = plan.config
        // Frames produced before STREAM_STARTED and VIDEO_CONFIG are queued must not reach the PC.
        outbox.disableVideo()
        try {
            pipeline.start(plan)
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
        outbox.enableVideo(interFrameCodec = config.codec == VideoCodec.H264)
        pipeline.requestKeyframe()
        Log.i(TAG, "Streaming ${config.toJson()} (${plan.sessionKind}, range ${plan.fpsRange}, cap ${plan.encoderFpsCap})")
        onStatus(StreamingStatus.Streaming(name, config, transport))
    }

    private fun onPipelineFailure(code: String, message: String) {
        Log.w(TAG, "Stream failed: $message")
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
