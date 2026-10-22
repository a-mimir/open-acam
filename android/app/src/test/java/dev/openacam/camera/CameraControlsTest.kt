package dev.openacam.camera

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class CameraControlsTest {

    /** Camera 0 of the reference phone (docs/devices/huawei-y9s-stk-lx3.txt). */
    private val rearCamera = ControlCapabilities(
        exposureCompensation = -8..8,
        exposureCompensationStep = 0.5,
        aeLock = true,
        iso = 50..3200,
        exposureTimeNs = 100_000L..1_000_000_000L,
        awbPresets = listOf(AwbPreset.AUTO, AwbPreset.INCANDESCENT, AwbPreset.FLUORESCENT, AwbPreset.DAYLIGHT, AwbPreset.CLOUDY_DAYLIGHT),
        awbLock = true,
        maxFocusDistance = 14f,
        maxZoom = 6f,
        torch = true,
        antibanding = listOf(Antibanding.AUTO, Antibanding.HZ_50, Antibanding.HZ_60),
        stabilization = true,
    )
    private val regular = rearCamera.forStream(SessionKind.REGULAR, fps = 30)

    private fun update(json: String, from: CameraControls = CameraControls(), measured: MeasuredValues? = null) =
        from.update(JSONObject(json), regular, measured)

    @Test
    fun clampsValuesToTheirRanges() {
        val controls = update("""{"exposureCompensation":20,"zoom":9.5,"focusMode":"manual","focusDistance":30}""")

        assertEquals(8, controls.exposureCompensation)
        assertEquals(6f, controls.zoom)
        assertEquals(14f, controls.focusDistance)
    }

    @Test
    fun onlyChangesTheFieldsSent() {
        val before = CameraControls(zoom = 2f, torch = true, awbMode = AwbPreset.DAYLIGHT)

        val after = update("""{"aeLock":true}""", from = before)

        assertEquals(before.copy(aeLock = true), after)
    }

    @Test
    fun ignoresUnavailableControlsAndValues() {
        val frontCamera = ControlCapabilities(exposureCompensation = -8..8, exposureCompensationStep = 0.5)
        val json = JSONObject("""{"torch":true,"focusMode":"manual","awbMode":"daylight","stabilization":true,"exposureMode":"manual"}""")

        val controls = CameraControls().update(json, frontCamera.forStream(SessionKind.REGULAR, 30), null)

        assertEquals(CameraControls(), controls)
        assertEquals(AwbPreset.AUTO, update("""{"awbMode":"shade"}""").awbMode)
        assertEquals(Antibanding.AUTO, update("""{"antibanding":"off"}""").antibanding)
    }

    @Test
    fun manualExposureStartsFromTheMeasuredValues() {
        val measured = MeasuredValues(iso = 640, exposureTimeNs = 20_000_000L, focusDistance = 3.5f)

        val exposure = update("""{"exposureMode":"manual"}""", measured = measured)
        val focus = update("""{"focusMode":"manual"}""", measured = measured)

        assertEquals(ControlMode.MANUAL, exposure.exposureMode)
        assertEquals(640, exposure.iso)
        assertEquals(20_000_000L, exposure.exposureTimeNs)
        assertEquals(3.5f, focus.focusDistance)
    }

    @Test
    fun switchingBackToManualPrefersFreshMeasurements() {
        val earlier = CameraControls(exposureMode = ControlMode.AUTO, iso = 100, exposureTimeNs = 1_000_000L)

        val controls = update("""{"exposureMode":"manual"}""", from = earlier, measured = MeasuredValues(800, 30_000_000L, null))

        assertEquals(800, controls.iso)
        assertEquals(30_000_000L, controls.exposureTimeNs)
    }

    @Test
    fun manualExposureNeverExceedsOneFrame() {
        assertEquals(100_000L..33_333_333L, regular.exposureTimeNs)

        val controls = update("""{"exposureMode":"manual","iso":10,"exposureTimeNs":500000000}""")

        assertEquals(50, controls.iso)
        assertEquals(33_333_333L, controls.exposureTimeNs)
    }

    @Test
    fun highSpeedStreamsKeepOnlyTheControlsTheyHonor() {
        val highSpeed = rearCamera.forStream(SessionKind.HIGH_SPEED, fps = 60)

        assertEquals(-8..8, highSpeed.exposureCompensation)
        assertTrue(highSpeed.aeLock && highSpeed.awbLock)
        assertEquals(6f, highSpeed.maxZoom)
        assertFalse(highSpeed.manualExposure || highSpeed.torch || highSpeed.stabilization)
        assertTrue(highSpeed.awbPresets.isEmpty() && highSpeed.antibanding.isEmpty())
        assertNull(highSpeed.maxFocusDistance)
        assertEquals(setOf("exposureCompensation", "aeLock", "awbLock", "zoom"), highSpeed.toJson().keys().asSequence().toSet())
    }

    @Test
    fun describesTheAvailableControls() {
        val json = regular.toJson()

        assertEquals(0.5, json.getJSONObject("exposureCompensation").getDouble("step"), 0.0)
        assertEquals(33_333_333L, json.getJSONObject("manualExposure").getLong("exposureTimeMaxNs"))
        assertEquals("cloudy-daylight", json.getJSONArray("awbModes").getString(4))
        assertEquals(14.0, json.getJSONObject("focusDistance").getDouble("max"), 0.0)
        assertEquals("50hz", json.getJSONArray("antibandingModes").getString(1))
        assertTrue(json.getBoolean("torch"))
    }

    @Test
    fun valuesOmitUnsetManualSettings() {
        val json = CameraControls().toJson()

        assertFalse(json.has("iso") || json.has("exposureTimeNs") || json.has("focusDistance"))
        assertEquals("auto", json.getString("exposureMode"))
        assertEquals(1.0, json.getDouble("zoom"), 0.0)
    }
}
