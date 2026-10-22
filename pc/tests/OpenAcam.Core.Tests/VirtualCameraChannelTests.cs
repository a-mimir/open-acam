using OpenAcam.Shared;

namespace OpenAcam.Core.Tests;

public class VirtualCameraChannelTests
{
    [Fact]
    public void FormatMessagesRoundTrip()
    {
        var message = new byte[VirtualCameraChannel.FormatMessageSize];
        VirtualCameraChannel.WriteFormat(message, new VideoFormat(1280, 720, 60));

        Assert.True(VirtualCameraChannel.TryReadFormat(message, out var format));
        Assert.Equal(new VideoFormat(1280, 720, 60), format);
    }

    [Fact]
    public void AnEmptyFormatMeansStopped()
    {
        var message = new byte[VirtualCameraChannel.FormatMessageSize];
        VirtualCameraChannel.WriteFormat(message, default);

        Assert.True(VirtualCameraChannel.TryReadFormat(message, out var format));
        Assert.True(format.IsEmpty);
    }

    [Fact]
    public void RejectsInvalidFormats()
    {
        var message = new byte[VirtualCameraChannel.FormatMessageSize];
        VirtualCameraChannel.WriteFormat(message, new VideoFormat(1281, 720, 30)); // odd width cannot be NV12

        Assert.False(VirtualCameraChannel.TryReadFormat(message, out _));
        Assert.False(VirtualCameraChannel.TryReadFormat(new byte[VirtualCameraChannel.FormatMessageSize], out _)); // no magic
    }

    [Fact]
    public void FrameHeadersRoundTrip()
    {
        var header = new byte[VirtualCameraChannel.FrameHeaderSize];
        var length = VirtualCameraChannel.Nv12Size(640, 360);
        VirtualCameraChannel.WriteFrameHeader(header, 640, 360, timestamp: 123, length);

        Assert.True(VirtualCameraChannel.TryReadFrameHeader(header, out var width, out var height, out var read));
        Assert.Equal((640, 360, length), (width, height, read));
    }

    [Fact]
    public void RejectsFrameHeadersWithAWrongLength()
    {
        var header = new byte[VirtualCameraChannel.FrameHeaderSize];
        VirtualCameraChannel.WriteFrameHeader(header, 640, 360, timestamp: 0, length: 100);

        Assert.False(VirtualCameraChannel.TryReadFrameHeader(header, out _, out _, out _));
    }

    [Fact]
    public void OffersValidFormatsWith720p30First()
    {
        Assert.Equal(new VideoFormat(1280, 720, 30), VirtualCameraChannel.Formats[0]);
        Assert.All(VirtualCameraChannel.Formats, format => Assert.True(format.IsValid));
    }
}
