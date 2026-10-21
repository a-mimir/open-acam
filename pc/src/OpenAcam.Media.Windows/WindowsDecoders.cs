using OpenAcam.Core.Protocol;
using OpenAcam.Core.Video;

namespace OpenAcam.Media.Windows;

public static class WindowsDecoders
{
    /// <summary>Creates the decoder for a stream; call it on the thread that will use the decoder.</summary>
    public static IVideoDecoder Create(VideoConfig config) => config.Codec switch
    {
        VideoCodec.Mjpeg => new WicJpegDecoder(),
        VideoCodec.H264 => new MediaFoundationH264Decoder(config.Width, config.Height, config.Fps),
        _ => throw new NotSupportedException($"Unsupported codec {config.Codec}"),
    };
}
