package dev.openacam.protocol

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Test

class StreamConfigTest {

    @Test
    fun parsesAllFields() {
        val json = JSONObject(
            """{"cameraId":"2","width":1280,"height":720,"fps":60,"codec":"h264",
               "jpegQuality":70,"bitrate":12000000,"keyframeIntervalMs":500}""",
        )
        val config = StreamConfig.parse(json)
        assertEquals(StreamConfig("2", 1280, 720, 60, VideoCodec.H264, 70, 12_000_000, 500), config)
    }

    @Test
    fun appliesDefaultsToOptionalFields() {
        val config = StreamConfig.parse(JSONObject("""{"cameraId":"0","width":640,"height":480,"fps":30,"codec":"mjpeg"}"""))
        assertEquals(StreamConfig.DEFAULT_JPEG_QUALITY, config.jpegQuality)
        assertEquals(StreamConfig.DEFAULT_BITRATE, config.bitrate)
        assertEquals(StreamConfig.DEFAULT_KEYFRAME_INTERVAL_MS, config.keyframeIntervalMs)
    }

    @Test
    fun roundTripsThroughJson() {
        val config = StreamConfig("1", 1920, 1080, 30, VideoCodec.MJPEG, jpegQuality = 90)
        assertEquals(config, StreamConfig.parse(config.toJson()))
    }

    @Test(expected = InvalidConfigException::class)
    fun rejectsUnknownCodec() {
        StreamConfig.parse(JSONObject("""{"cameraId":"0","width":640,"height":480,"fps":30,"codec":"vp9"}"""))
    }

    @Test(expected = InvalidConfigException::class)
    fun rejectsMissingSize() {
        StreamConfig.parse(JSONObject("""{"cameraId":"0","fps":30,"codec":"mjpeg"}"""))
    }
}
