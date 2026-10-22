package dev.openacam.streaming

import android.net.LocalServerSocket
import android.net.LocalSocket
import android.net.LocalSocketAddress
import android.util.Log
import dev.openacam.protocol.Protocol
import java.io.IOException
import kotlin.concurrent.thread

/**
 * Listens on the abstract Unix socket [Protocol.SOCKET_NAME], reached from the PC through
 * `adb forward tcp:0 localabstract:openacam`. Only adbd (shell) and root may connect, so other apps
 * on the phone cannot watch the camera.
 */
class UsbServer(private val sessions: SessionManager) {
    private var serverSocket: LocalServerSocket? = null
    @Volatile private var running = false

    fun start() {
        serverSocket = LocalServerSocket(Protocol.SOCKET_NAME)
        running = true
        thread(name = "UsbServer") { acceptLoop() }
    }

    fun stop() {
        if (!running) return
        running = false
        // close() does not interrupt a blocked accept() on every Android version; a dummy connection does.
        runCatching { LocalSocket().use { it.connect(LocalSocketAddress(Protocol.SOCKET_NAME)) } }
        runCatching { serverSocket?.close() }
        serverSocket = null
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
                runCatching { socket.close() }
                break
            }
            val uid = runCatching { socket.peerCredentials.uid }.getOrDefault(-1)
            if (uid != SHELL_UID && uid != ROOT_UID) {
                Log.w(TAG, "Rejected a connection from uid $uid")
                runCatching { socket.close() }
                continue
            }
            sessions.accept(LocalSocketConnection(socket))
        }
    }

    private companion object {
        const val TAG = "UsbServer"
        const val ROOT_UID = 0
        const val SHELL_UID = 2000
    }
}
