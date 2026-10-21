package dev.openacam.encoder

/** Helpers for H.264 Annex-B byte streams (NAL units separated by 00 00 01 or 00 00 00 01). */
object AnnexB {

    private const val NAL_TYPE_SPS = 7

    /** Whether the first NAL unit of [data] is a sequence parameter set. */
    fun startsWithSps(data: ByteArray): Boolean {
        val header = firstNalHeaderIndex(data) ?: return false
        return data[header].toInt() and 0x1F == NAL_TYPE_SPS
    }

    private fun firstNalHeaderIndex(data: ByteArray): Int? {
        var zeros = 0
        for (i in data.indices) {
            val value = data[i].toInt()
            when {
                value == 0 -> zeros++
                value == 1 && zeros >= 2 -> return if (i + 1 < data.size) i + 1 else null
                else -> return null
            }
        }
        return null
    }
}
