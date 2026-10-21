package dev.openacam.streaming

import android.content.Context
import android.net.LocalServerSocket
import android.net.LocalSocket
import android.net.LocalSocketAddress
import android.util.Log
import dev.openacam.camera.CameraCatalog
import dev.openacam.protocol.ErrorCode
import dev.openacam.protocol.Message
import dev.openacam.protocol.MessageCodec
import dev.openacam.protocol.Protocol
import java.io.DataOutputStream
import java.io.IOException
import kotlin.concurrent.thread
import kotlinx.coroutines.CoroutineScope

/**
 * Listens on the abstract Unix socket [Protocol.SOCKET_NAME], reached from the PC through
 * `adb forward tcp:0 localabstract:openacam`. Only adbd (shell) and root may connect, so other apps
 * on the phone cannot watch the camera.
 */
class StreamServer(
    private val context: Context,
    private val catalog: CameraCatalog,
    private val scope: CoroutineScope,
    private val onStatus: (StreamingStatus) -> Unit,
) {
    private var serverSocket: LocalServerSocket? = null
    @Volatile private var running = false
    private val lock = Any()
    private var session: ClientSession? = null

    fun start() {
        serverSocket = LocalServerSocket(Protocol.SOCKET_NAME)
        running = true
        thread(name = "StreamServer") { acceptLoop() }
    }

    fun stop() {
        if (!running) return
        running = false
        // close() does not interrupt a blocked accept() on every Android version; a dummy connection does.
        runCatching { LocalSocket().use { it.connect(LocalSocketAddress(Protocol.SOCKET_NAME)) } }
        runCatching { serverSocket?.close() }
        serverSocket = null
        synchronized(lock) {
            session?.close()
            session = null
        }
    }

    private fun acceptLoop() {
        val server = serverSocket ?: return
        while (running) {
            val socket = try {
                server.accept()
            } catch (e: IOException) {
                if (running) Log.w(TAG, "accept() failed", e)
                break
            }
            if (!running) {
                socket.closeQuietly()
                break
            }
            val uid = runCatching { socket.peerCredentials.uid }.getOrDefault(-1)
            if (uid != SHELL_UID && uid != ROOT_UID) {
                Log.w(TAG, "Rejected a connection from uid $uid")
                socket.closeQuietly()
                continue
            }
            // A PC that reconnects right away must not get "busy" while its old session releases the camera.
            val previous = synchronized(lock) { session }
            if (previous != null && previous.isClosing) previous.awaitFinished(PREVIOUS_SESSION_WAIT_MS)
            synchronized(lock) {
                if (session != null) {
                    rejectBusy(socket)
                } else {
                    session = ClientSession(context, socket, catalog, scope, onStatus, ::onSessionClosed).also { it.start() }
                }
            }
        }
    }

    private fun onSessionClosed(closed: ClientSession) {
        synchronized(lock) {
            if (session === closed) session = null
        }
        if (running) onStatus(StreamingStatus.Listening)
    }

    private fun rejectBusy(socket: LocalSocket) {
        runCatching {
            val output = DataOutputStream(socket.outputStream)
            MessageCodec.write(output, Message.error(ErrorCode.BUSY, "Another PC is already connected"))
            output.flush()
        }
        socket.closeQuietly()
    }

    private fun LocalSocket.closeQuietly() {
        runCatching { close() }
    }

    private companion object {
        const val TAG = "StreamServer"
        const val ROOT_UID = 0
        const val SHELL_UID = 2000
        const val PREVIOUS_SESSION_WAIT_MS = 3_000L
    }
}
