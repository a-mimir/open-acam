package dev.openacam.streaming

import java.util.Random
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test

class PairingManagerTest {

    private val store = InMemoryStore()
    private val pairing = PairingManager(store, Random(42))

    @Test
    fun asksForAPinWithoutCredentials() {
        assertEquals(PairingResult.PinRequired, pairing.authenticate(pin = null, token = null))
        assertEquals(PairingResult.PinRequired, pairing.authenticate(pin = null, token = "unknown"))
    }

    @Test
    fun theRightPinIssuesATokenThatWorksLater() {
        val result = pairing.authenticate(pin = pairing.pin.value, token = null)

        val token = (result as PairingResult.Accepted).newToken
        assertNotNull(token)
        assertEquals(PairingResult.Accepted(newToken = null), pairing.authenticate(pin = null, token = token))
        assertEquals(1, pairing.pairedCount)
    }

    @Test
    fun onlyTokenHashesAreStored() {
        val token = (pairing.authenticate(pairing.pin.value, null) as PairingResult.Accepted).newToken!!

        assertTrue(token !in store.hashes)
        assertTrue(PairingManager.hash(token) in store.hashes)
    }

    @Test
    fun aSuccessfulPairingRenewsThePin() {
        val pin = pairing.pin.value
        pairing.authenticate(pin, null)

        assertNotEquals(pin, pairing.pin.value)
        assertEquals(PairingResult.InvalidPin, pairing.authenticate(pin, null))
    }

    @Test
    fun threeWrongPinsRenewThePin() {
        val pin = pairing.pin.value
        val wrong = if (pin == "000000") "111111" else "000000"
        repeat(PairingManager.MAX_FAILED_ATTEMPTS - 1) {
            assertEquals(PairingResult.InvalidPin, pairing.authenticate(wrong, null))
            assertEquals(pin, pairing.pin.value)
        }
        assertEquals(PairingResult.InvalidPin, pairing.authenticate(wrong, null))

        assertNotEquals(pin, pairing.pin.value)
    }

    @Test
    fun forgettingRevokesEveryToken() {
        val token = (pairing.authenticate(pairing.pin.value, null) as PairingResult.Accepted).newToken
        pairing.forgetAll()

        assertEquals(PairingResult.PinRequired, pairing.authenticate(null, token))
        assertEquals(0, pairing.pairedCount)
    }

    @Test
    fun pinsHaveSixDigits() {
        assertTrue(pairing.pin.value.matches(Regex("\\d{6}")))
    }

    private class InMemoryStore : PairingStore {
        var hashes: Set<String> = emptySet()

        override fun load(): Set<String> = hashes

        override fun save(tokenHashes: Set<String>) {
            hashes = tokenHashes
        }
    }
}
