using System.Buffers.Binary;
using System.Text;
using OpenAcam.Core.Protocol;

namespace OpenAcam.Core.Tests;

public class ProtocolTests
{
    [Fact]
    public async Task EncodedMessagesRoundTrip()
    {
        var message = new Message(MessageType.Hello, 0, """{"a":1}"""u8.ToArray());
        var bytes = MessageCodec.Encode(message);

        Assert.Equal(new byte[] { 0x01, 0, 0, 0, 0, 0, 0, 7 }, bytes[..ProtocolConstants.HeaderSize]);
        var read = await new MessageReader(new MemoryStream(bytes)).ReadAsync(CancellationToken.None);
        Assert.Equal(MessageType.Hello, read.Type);
        Assert.Equal(message.Payload, read.Payload);
    }

    [Fact]
    public void RejectsOversizedPayloads()
    {
        var header = new byte[ProtocolConstants.HeaderSize];
        header[0] = (byte)MessageType.VideoFrame;
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), ProtocolConstants.MaxPayload + 1);

        Assert.Throws<ProtocolException>(() => MessageCodec.ParseHeader(header));
    }

    [Fact]
    public void VideoFramesCarryTheirPresentationTime()
    {
        var payload = new byte[10];
        BinaryPrimitives.WriteInt64BigEndian(payload, 0x0102030405060708);
        payload[8] = 9;
        payload[9] = 10;

        var frame = MessageCodec.ParseVideoFrame(new Message(MessageType.VideoFrame, (byte)FrameFlags.Keyframe, payload));

        Assert.Equal(0x0102030405060708, frame.PtsUs);
        Assert.True(frame.IsKeyframe);
        Assert.False(frame.IsCodecConfig);
        Assert.Equal(new byte[] { 9, 10 }, frame.Data.ToArray());
    }

    [Fact]
    public void StreamConfigUsesProtocolNames()
    {
        var json = Encoding.UTF8.GetString(ProtocolJson.Serialize(new StreamConfig("0", 1280, 720, 60, VideoCodec.H264)));

        Assert.Equal(
            """{"cameraId":"0","width":1280,"height":720,"fps":60,"codec":"h264","jpegQuality":85,"bitrate":8000000,"keyframeIntervalMs":1000}""",
            json);
    }

    [Fact]
    public void ParsesCapabilitiesSentByThePhone()
    {
        // Trimmed from a real Huawei Y9s answer.
        var json = """
            {"cameras":[{"id":"0","facing":"back","sensorOrientation":90,"modes":[
              {"width":1920,"height":1080,"mjpeg":[12,14,15,20,25,28,30],"h264":[12,14,15,20,25,28,30]},
              {"width":1280,"height":720,"mjpeg":[12,14,15,20,25,28,30],"h264":[12,14,15,20,25,28,30,60,120]}]},
             {"id":"4","facing":"back","sensorOrientation":90,"modes":[{"width":1600,"height":1200,"mjpeg":[12,14,15,20,25,28]}]}]}
            """u8;

        var capabilities = ProtocolJson.Deserialize<Capabilities>(json);

        Assert.Equal(["0", "4"], capabilities.Cameras.Select(c => c.Id));
        var hd = capabilities.Cameras[0].Modes[1];
        Assert.Equal([12, 14, 15, 20, 25, 28, 30, 60, 120], hd.FrameRates(VideoCodec.H264));
        Assert.Empty(capabilities.Cameras[1].Modes[0].FrameRates(VideoCodec.H264));
    }

    [Fact]
    public void MalformedJsonIsAProtocolError()
    {
        Assert.Throws<ProtocolException>(() => ProtocolJson.Deserialize<HelloAck>("{not json"u8));
    }
}
