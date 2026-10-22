package dev.openacam.streaming

import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import java.math.BigInteger
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.util.Date
import java.util.concurrent.TimeUnit
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLServerSocketFactory
import javax.security.auth.x500.X500Principal

/**
 * The phone's TLS identity for WiFi: an EC key in the Android keystore (never leaves the device) with a
 * self-signed certificate. PCs pin its SHA-256 fingerprint when they pair.
 */
object TlsIdentity {

    private const val KEYSTORE = "AndroidKeyStore"
    private const val ALIAS = "openacam-tls"
    private val VALIDITY_MS = TimeUnit.DAYS.toMillis(365L * 25)

    fun serverSocketFactory(): SSLServerSocketFactory {
        val keyStore = loadKeyStore()
        val keyManagers = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm())
            .apply { init(keyStore, null) }
            .keyManagers
        return SSLContext.getInstance("TLS").apply { init(keyManagers, null, null) }.serverSocketFactory
    }

    private fun loadKeyStore(): KeyStore {
        val keyStore = KeyStore.getInstance(KEYSTORE).apply { load(null) }
        if (!keyStore.containsAlias(ALIAS)) generate()
        return keyStore
    }

    private fun generate() {
        val now = System.currentTimeMillis()
        val spec = KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_SIGN or KeyProperties.PURPOSE_VERIFY)
            // TLS 1.2 signs pre-hashed data (NONE); TLS 1.3 uses the SHA-2 digests.
            .setDigests(KeyProperties.DIGEST_NONE, KeyProperties.DIGEST_SHA256, KeyProperties.DIGEST_SHA384, KeyProperties.DIGEST_SHA512)
            .setCertificateSubject(X500Principal("CN=OpenACam"))
            .setCertificateSerialNumber(BigInteger.valueOf(now))
            .setCertificateNotBefore(Date(now - TimeUnit.DAYS.toMillis(1)))
            .setCertificateNotAfter(Date(now + VALIDITY_MS))
            .build()
        KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, KEYSTORE).apply {
            initialize(spec)
            generateKeyPair()
        }
    }
}
