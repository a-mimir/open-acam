package dev.openacam.encoder

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class AnnexBTest {

    @Test
    fun detectsSpsAfterFourByteStartCode() {
        assertTrue(AnnexB.startsWithSps(bytes(0, 0, 0, 1, 0x67, 0x42)))
    }

    @Test
    fun detectsSpsAfterThreeByteStartCode() {
        assertTrue(AnnexB.startsWithSps(bytes(0, 0, 1, 0x27)))
    }

    @Test
    fun idrSliceIsNotSps() {
        assertFalse(AnnexB.startsWithSps(bytes(0, 0, 0, 1, 0x65, 0x88)))
    }

    @Test
    fun dataWithoutStartCodeIsNotSps() {
        assertFalse(AnnexB.startsWithSps(bytes(0x67, 0x42)))
        assertFalse(AnnexB.startsWithSps(bytes(0, 0, 0, 1)))
    }

    private fun bytes(vararg values: Int) = ByteArray(values.size) { values[it].toByte() }
}
