package dev.openacam.streaming

import android.content.Context
import androidx.core.content.edit
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Base64
import java.util.Locale
import java.util.Random
import java.util.UUID
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

sealed interface PairingResult {
    /** [newToken] is set right after a PIN was accepted; the PC stores it for later connections. */
    data class Accepted(val newToken: String?) : PairingResult
    data object PinRequired : PairingResult
    data object InvalidPin : PairingResult
}

/** Persists paired PCs. Only SHA-256 hashes of their tokens are kept. */
interface PairingStore {
    fun load(): Set<String>
    fun save(tokenHashes: Set<String>)
}

/**
 * WiFi pairing (docs/protocol.md "WiFi pairing"): the phone shows a 6-digit PIN; a PC that types it gets a
 * long random token for later connections. Three wrong PINs in a row, or a successful pairing, renew the PIN.
 */
class PairingManager(private val store: PairingStore, private val random: Random = SecureRandom()) {

    private val mutablePin = MutableStateFlow(newPin())
    private var failedAttempts = 0

    /** The PIN currently shown on the phone. */
    val pin: StateFlow<String> = mutablePin.asStateFlow()

    val pairedCount: Int
        @Synchronized get() = store.load().size

    @Synchronized
    fun authenticate(pin: String?, token: String?): PairingResult {
        if (token != null && hash(token) in store.load()) return PairingResult.Accepted(newToken = null)
        if (pin == null) return PairingResult.PinRequired
        if (!MessageDigest.isEqual(pin.toByteArray(), mutablePin.value.toByteArray())) {
            if (++failedAttempts >= MAX_FAILED_ATTEMPTS) renewPin()
            return PairingResult.InvalidPin
        }
        val token = newToken()
        store.save(store.load() + hash(token))
        renewPin()
        return PairingResult.Accepted(token)
    }

    @Synchronized
    fun forgetAll() {
        store.save(emptySet())
    }

    private fun renewPin() {
        failedAttempts = 0
        mutablePin.value = newPin()
    }

    private fun newPin(): String = String.format(Locale.ROOT, "%06d", random.nextInt(1_000_000))

    private fun newToken(): String {
        val bytes = ByteArray(TOKEN_BYTES).also(random::nextBytes)
        return Base64.getUrlEncoder().withoutPadding().encodeToString(bytes)
    }

    companion object {
        const val MAX_FAILED_ATTEMPTS = 3
        private const val TOKEN_BYTES = 32

        @Volatile private var instance: PairingManager? = null

        /** The process-wide instance, shared by the service (authentication) and the UI (PIN display). */
        fun get(context: Context): PairingManager = instance ?: synchronized(this) {
            instance ?: PairingManager(SharedPreferencesPairingStore(context.applicationContext)).also { instance = it }
        }

        fun hash(token: String): String =
            MessageDigest.getInstance("SHA-256").digest(token.toByteArray()).joinToString("") { "%02x".format(it) }
    }
}

private class SharedPreferencesPairingStore(context: Context) : PairingStore {
    private val preferences = context.getSharedPreferences("pairing", Context.MODE_PRIVATE)

    override fun load(): Set<String> = preferences.getStringSet(KEY, emptySet()).orEmpty().toSet()

    override fun save(tokenHashes: Set<String>) {
        preferences.edit { putStringSet(KEY, tokenHashes) }
    }

    private companion object {
        const val KEY = "token_hashes"
    }
}

/** A random id generated once per installation, so the PC can recognize a paired phone. */
object PhoneIdentity {
    private const val KEY = "phone_id"

    @Synchronized
    fun id(context: Context): String {
        val preferences = context.getSharedPreferences("identity", Context.MODE_PRIVATE)
        return preferences.getString(KEY, null) ?: UUID.randomUUID().toString().also {
            preferences.edit { putString(KEY, it) }
        }
    }
}
