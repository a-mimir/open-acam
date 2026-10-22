package dev.openacam.streaming

import android.net.LocalSocket
import java.io.InputStream
import java.io.OutputStream
import javax.net.ssl.SSLSocket

enum class Transport { USB, WIFI }

/** A connected PC, over USB (adb local socket) or WiFi (TLS). */
interface ClientConnection {
    val input: InputStream
    val output: OutputStream
    val transport: Transport

    /** Anyone on the network can reach the WiFi port, so those PCs must pair with a PIN or present a token. */
    val requiresPairing: Boolean get() = transport == Transport.WIFI

    /** Closes the connection, unblocking pending reads on other threads. */
    fun close()
}

class LocalSocketConnection(private val socket: LocalSocket) : ClientConnection {
    override val input: InputStream = socket.inputStream
    override val output: OutputStream = socket.outputStream
    override val transport = Transport.USB

    override fun close() {
        // close() alone does not wake a thread blocked in read() on every Android version.
        runCatching { socket.shutdownInput() }
        runCatching { socket.shutdownOutput() }
        runCatching { socket.close() }
    }
}

class TlsSocketConnection(private val socket: SSLSocket) : ClientConnection {
    override val input: InputStream = socket.inputStream
    override val output: OutputStream = socket.outputStream
    override val transport = Transport.WIFI

    override fun close() {
        runCatching { socket.close() }
    }
}
