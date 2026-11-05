using OpenAcam.Core.Protocol;
using OpenAcam.Core.Video;

namespace OpenAcam.Media.Windows;

public static class WindowsDecoders
{
    /// <summary>Creates the decoder for a stream; call it on the thread that will use the decoder.</summary>
    /// <param name="preferHardware">Decode H.264 on the GPU when it can (falls back to software).</param>
    public static IVideoDecoder Create(VideoConfig config, bool preferHardware = true) => config.Codec switch
    {
        VideoCodec.Mjpeg => new WicJpegDecoder(),
        VideoCodec.H264 => new MediaFoundationH264Decoder(config.Width, config.Height, config.Fps, preferHardware),
        _ => throw new NotSupportedException($"Unsupported codec {config.Codec}"),
    };

    /// <summary>Short developer-facing name of a decoder, for logs and the CLI.</summary>
    public static string Describe(IVideoDecoder decoder) => decoder switch
    {
        MediaFoundationH264Decoder { IsHardware: true } => "Media Foundation H.264 (GPU)",
        MediaFoundationH264Decoder => "Media Foundation H.264 (software)",
        WicJpegDecoder => "WIC JPEG",
        _ => decoder.GetType().Name,
    };
}
