using System.Text.Json.Serialization;

namespace OpenAcam.Core.Protocol;

public enum VideoCodec
{
    [JsonStringEnumMemberName("mjpeg")] Mjpeg,
    [JsonStringEnumMemberName("h264")] H264,
}

public sealed record HelloRequest(int ProtocolVersion, string ClientName, string? Pin = null);

public sealed record HelloAck(int ProtocolVersion, string AppVersion, string Manufacturer, string Model, int AndroidSdk);

public sealed record ErrorMessage(string Code, string Message);

public sealed record PingMessage(long T);

public sealed record Capabilities(IReadOnlyList<CameraCapabilities> Cameras);

public sealed record CameraCapabilities(string Id, string Facing, int SensorOrientation, IReadOnlyList<CameraMode> Modes);

/// <summary>A size and the frame rates each codec offers at it; a null list means the codec is unavailable.</summary>
public sealed record CameraMode(int Width, int Height, IReadOnlyList<int>? Mjpeg, IReadOnlyList<int>? H264)
{
    public IReadOnlyList<int> FrameRates(VideoCodec codec) => (codec == VideoCodec.Mjpeg ? Mjpeg : H264) ?? [];
}

public sealed record StreamConfig(
    string CameraId,
    int Width,
    int Height,
    int Fps,
    VideoCodec Codec,
    int JpegQuality = 85,
    int Bitrate = 8_000_000,
    int KeyframeIntervalMs = 1_000);

public sealed record VideoConfig(VideoCodec Codec, int Width, int Height, int Fps, int Rotation);
