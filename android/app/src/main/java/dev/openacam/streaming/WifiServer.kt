package dev.openacam.streaming

import android.content.Context
import android.net.ConnectivityManager
import android.net.LinkProperties
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.os.Build
import android.util.Log
import dev.openacam.protocol.Protocol
import java.io.IOException
import java.net.Inet4Address
import java.net.InetSocketAddress
import javax.net.ssl.SSLServerSocket
import javax.net.ssl.SSLSocket
import kotlin.concurrent.thread

/**
 * TLS server on [Protocol.WIFI_PORT] for PCs on the local network. Connections are authenticated by the
 * session (PIN or pairing token), see docs/protocol.md "WiFi pairing".
 */
class WifiServer(private val sessions: SessionManager) {
    private var serverSocket: SSLServerSocket? = null
    @Volatile private var running = false

    fun start() {
        val socket = TlsIdentity.serverSocketFactory().createServerSocket() as SSLServerSocket
        socket.reuseAddress = true
        socket.bind(InetSocketAddress(Protocol.WIFI_PORT))
        serverSocket = socket
        running = true
        thread(name = "WifiServer") { acceptLoop(socket) }
    }

    fun stop() {
        running = false
        runCatching { serverSocket?.close() }
        serverSocket = null
    }

    private fun acceptLoop(server: SSLServerSocket) {
        while (running) {
            val socket = try {
                server.accept() as SSLSocket
            } catch (e: IOException) {
                if (running) Log.w(TAG, "accept() failed", e)
                break
            }
            // A slow or hostile client must not block other connections during its handshake.
            thread(name = "WifiHandshake") { handshake(socket) }
        }
    }

    private fun handshake(socket: SSLSocket) {
        try {
            socket.tcpNoDelay = true
            socket.sendBufferSize = SEND_BUFFER_BYTES
            socket.soTimeout = HANDSHAKE_TIMEOUT_MS
            socket.startHandshake()
            socket.soTimeout = 0
            sessions.accept(TlsSocketConnection(socket))
        } catch (e: Exception) {
            Log.i(TAG, "TLS handshake with ${socket.inetAddress?.hostAddress} failed: ${e.message}")
            runCatching { socket.close() }
        }
    }

    private companion object {
        const val TAG = "WifiServer"
        const val HANDSHAKE_TIMEOUT_MS = 10_000
        const val SEND_BUFFER_BYTES = 512 * 1024
    }
}

/** Advertises the WiFi server as `_openacam._tcp` so PCs find it without typing an address. */
class NsdAdvertiser(context: Context, private val phoneId: String) {
    private val nsd = context.getSystemService(NsdManager::class.java)
    private var listener: NsdManager.RegistrationListener? = null

    fun start() {
        if (listener != null) return
        val info = NsdServiceInfo().apply {
            serviceName = "OpenACam ${Build.MODEL}"
            serviceType = Protocol.MDNS_SERVICE_TYPE
            port = Protocol.WIFI_PORT
            setAttribute("id", phoneId)
            setAttribute("model", Build.MODEL)
            setAttribute("proto", Protocol.VERSION.toString())
        }
        val registration = object : NsdManager.RegistrationListener {
            override fun onServiceRegistered(serviceInfo: NsdServiceInfo) {
                Log.i(TAG, "Advertising ${serviceInfo.serviceName}")
            }

            override fun onRegistrationFailed(serviceInfo: NsdServiceInfo, errorCode: Int) {
                Log.w(TAG, "mDNS registration failed: $errorCode")
            }

            override fun onServiceUnregistered(serviceInfo: NsdServiceInfo) = Unit

            override fun onUnregistrationFailed(serviceInfo: NsdServiceInfo, errorCode: Int) = Unit
        }
        listener = registration
        nsd.registerService(info, NsdManager.PROTOCOL_DNS_SD, registration)
    }

    fun stop() {
        listener?.let { runCatching { nsd.unregisterService(it) } }
        listener = null
    }

    private companion object {
        const val TAG = "NsdAdvertiser"
    }
}

/** Reports the phone's WiFi IPv4 address, or null while it is not on a WiFi network. */
class WifiNetworkMonitor(context: Context, private val onChanged: (String?) -> Unit) {
    private val connectivity = context.getSystemService(ConnectivityManager::class.java)
    private val networks = mutableMapOf<Network, LinkProperties>()
    private var registered = false

    private val callback = object : ConnectivityManager.NetworkCallback() {
        override fun onLinkPropertiesChanged(network: Network, linkProperties: LinkProperties) {
            synchronized(networks) { networks[network] = linkProperties }
            report()
        }

        override fun onLost(network: Network) {
            synchronized(networks) { networks.remove(network) }
            report()
        }
    }

    fun start() {
        if (registered) return
        val request = NetworkRequest.Builder().addTransportType(NetworkCapabilities.TRANSPORT_WIFI).build()
        connectivity.registerNetworkCallback(request, callback)
        registered = true
        report()
    }

    fun stop() {
        if (!registered) return
        runCatching { connectivity.unregisterNetworkCallback(callback) }
        registered = false
        synchronized(networks) { networks.clear() }
    }

    private fun report() {
        val address = synchronized(networks) {
            networks.values.flatMap { it.linkAddresses }.map { it.address }.filterIsInstance<Inet4Address>().firstOrNull()
        }
        onChanged(address?.hostAddress)
    }
}
