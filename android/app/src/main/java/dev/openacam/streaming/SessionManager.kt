package dev.openacam.streaming

import android.content.Context
import dev.openacam.camera.CameraCatalog
import dev.openacam.protocol.ErrorCode
import dev.openacam.protocol.Message
import dev.openacam.protocol.MessageCodec
import java.io.DataOutputStream
import kotlinx.coroutines.CoroutineScope

/** Keeps at most one [ClientSession], whichever server (USB or WiFi) accepted the connection. */
class SessionManager(
    private val context: Context,
    private val catalog: CameraCatalog,
    private val pairing: PairingManager,
    private val scope: CoroutineScope,
    private val onStatus: (StreamingStatus) -> Unit,
) {
    private val lock = Any()
    private var session: ClientSession? = null
    @Volatile private var open = true

    /** Called on the servers' accept threads. */
    fun accept(connection: ClientConnection) {
        // A PC that reconnects right away must not get "busy" while its old session releases the camera.
        val previous = synchronized(lock) { session }
        if (previous != null && previous.isClosing) previous.awaitFinished(PREVIOUS_SESSION_WAIT_MS)
        synchronized(lock) {
            when {
                !open -> connection.close()
                session != null -> rejectBusy(connection)
                else -> session = ClientSession(context, connection, catalog, pairing, scope, onStatus, ::onSessionClosed)
                    .also { it.start() }
            }
        }
    }

    /** Closes the current session if it uses [transport], for example when WiFi connections are turned off. */
    fun close(transport: Transport) {
        synchronized(lock) {
            if (session?.transport == transport) session?.close()
        }
    }

    fun closeAll() {
        open = false
        synchronized(lock) {
            session?.close()
            session = null
        }
    }

    private fun onSessionClosed(closed: ClientSession) {
        synchronized(lock) {
            if (session === closed) session = null
        }
        if (open) onStatus(StreamingStatus.Listening)
    }

    private fun rejectBusy(connection: ClientConnection) {
        runCatching {
            val output = DataOutputStream(connection.output)
            MessageCodec.write(output, Message.error(ErrorCode.BUSY, "Another PC is already connected"))
            output.flush()
        }
        connection.close()
    }

    private companion object {
        const val PREVIOUS_SESSION_WAIT_MS = 3_000L
    }
}
