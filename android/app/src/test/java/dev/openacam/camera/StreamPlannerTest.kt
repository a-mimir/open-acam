package dev.openacam.camera

import dev.openacam.protocol.InvalidConfigException
import dev.openacam.protocol.StreamConfig
import dev.openacam.protocol.VideoCodec
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

/** Uses a camera shaped like the Huawei Y9s main camera: 30 fps regular, 720p at 120 fps high-speed. */
class StreamPlannerTest {

    private val hd = VideoSize(1280, 720)
    private val fullHd = VideoSize(1920, 1080)
    private val highSpeedModes = listOf(HighSpeedMode(hd, FpsRange(30, 120)), HighSpeedMode(hd, FpsRange(120, 120)))
    private val modes = CameraModes.build(
        fixedRates = listOf(15, 30),
        yuvMaxFps = mapOf(hd to 30.0, fullHd to 30.0, VideoSize(4000, 3000) to 15.0),
        encoderMaxFps = mapOf(hd to 30.0, fullHd to 30.0),
        encoderSupports = { it.width <= 1920 },
        highSpeedModes = highSpeedModes,
    )
    private val camera = CameraInfo("0", "back", 90, modes, highSpeedModes, supportsContinuousVideoFocus = true)
    private val catalog = CameraCatalog(listOf(camera), h264EncoderName = "OMX.test.avc", maxBitrate = 30_000_000)

    @Test
    fun buildsModesForStandardSizesOnly() {
        assertEquals(listOf(fullHd, hd), modes.map { it.size })
        val hdMode = modes.first { it.size == hd }
        assertEquals(listOf(15, 30), hdMode.mjpegFps)
        assertEquals(listOf(15, 30, 60, 120), hdMode.h264Fps)
        assertEquals(listOf(15, 30), modes.first { it.size == fullHd }.h264Fps)
    }

    @Test
    fun mjpegUsesARegularSession() {
        val plan = StreamPlanner.plan(request(VideoCodec.MJPEG, hd, 30), catalog)
        assertEquals(SessionKind.REGULAR, plan.sessionKind)
        assertEquals(FpsRange(30, 30), plan.fpsRange)
        assertNull(plan.encoderFpsCap)
    }

    @Test
    fun mjpegClampsToTheHighestRegularRate() {
        val plan = StreamPlanner.plan(request(VideoCodec.MJPEG, hd, 60), catalog)
        assertEquals(30, plan.config.fps)
    }

    @Test
    fun h264At60UsesTheHighSpeedSessionCappedByTheEncoder() {
        val plan = StreamPlanner.plan(request(VideoCodec.H264, hd, 60), catalog)
        assertEquals(SessionKind.HIGH_SPEED, plan.sessionKind)
        assertEquals(FpsRange(120, 120), plan.fpsRange)
        assertEquals(60, plan.encoderFpsCap)
        assertEquals(60, plan.config.fps)
    }

    @Test
    fun h264At120RunsUncapped() {
        val plan = StreamPlanner.plan(request(VideoCodec.H264, hd, 120), catalog)
        assertEquals(SessionKind.HIGH_SPEED, plan.sessionKind)
        assertNull(plan.encoderFpsCap)
    }

    @Test
    fun h264At1080pFallsBackTo30() {
        val plan = StreamPlanner.plan(request(VideoCodec.H264, fullHd, 60), catalog)
        assertEquals(SessionKind.REGULAR, plan.sessionKind)
        assertEquals(30, plan.config.fps)
    }

    @Test
    fun requestsBelowEveryRateUseTheLowestOne() {
        assertEquals(15, StreamPlanner.plan(request(VideoCodec.MJPEG, hd, 5), catalog).config.fps)
    }

    @Test
    fun clampsQualityAndBitrate() {
        val config = request(VideoCodec.H264, hd, 30).copy(jpegQuality = 150, bitrate = 90_000_000)
        val plan = StreamPlanner.plan(config, catalog)
        assertEquals(100, plan.config.jpegQuality)
        assertEquals(30_000_000, plan.config.bitrate)
    }

    @Test(expected = InvalidConfigException::class)
    fun rejectsUnknownCameras() {
        StreamPlanner.plan(request(VideoCodec.MJPEG, hd, 30).copy(cameraId = "9"), catalog)
    }

    @Test(expected = InvalidConfigException::class)
    fun rejectsSizesTheCameraDoesNotOffer() {
        StreamPlanner.plan(request(VideoCodec.MJPEG, VideoSize(800, 600), 30), catalog)
    }

    @Test(expected = InvalidConfigException::class)
    fun rejectsH264WithoutAnEncoder() {
        val noEncoder = CameraCatalog(listOf(camera), h264EncoderName = null, maxBitrate = 0)
        StreamPlanner.plan(request(VideoCodec.H264, hd, 30), noEncoder)
    }

    private fun request(codec: VideoCodec, size: VideoSize, fps: Int) =
        StreamConfig("0", size.width, size.height, fps, codec)
}
