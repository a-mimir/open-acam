using System.Text.Json.Serialization;

namespace OpenAcam.Core.Protocol;

public enum VideoCodec
{
    [JsonStringEnumMemberName("mjpeg")] Mjpeg,
    [JsonStringEnumMemberName("h264")] H264,
}

/// <summary><see cref="Pin"/> and <see cref="Token"/> are only sent over WiFi (docs/protocol.md "WiFi pairing").</summary>
public sealed record HelloRequest(int ProtocolVersion, string ClientName, string? Pin = null, string? Token = null);

/// <summary><see cref="PairingToken"/> is only present right after a successful PIN pairing.</summary>
public sealed record HelloAck(
    int ProtocolVersion,
    string AppVersion,
    string Manufacturer,
    string Model,
    int AndroidSdk,
    string? PhoneId = null,
    string? PairingToken = null);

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
    int KeyframeIntervalMs = 1_000,
    CameraControls? Controls = null);

public sealed record VideoConfig(VideoCodec Codec, int Width, int Height, int Fps, int Rotation);

public sealed record AudioRequest(bool NoiseSuppression);

/// <summary>The audio the phone sends (docs/protocol.md "Audio"); <see cref="Codec"/> is <see cref="AudioCodecs.PcmS16Le"/>.</summary>
public sealed record AudioConfig(string Codec, int SampleRate, int Channels, bool NoiseSuppression);

public static class AudioCodecs
{
    /// <summary>Signed 16-bit little-endian PCM, channels interleaved.</summary>
    public const string PcmS16Le = "pcm_s16le";
}

/// <summary>
/// Camera control values (docs/protocol.md "Camera controls"). In SET_CONTROLS and START_STREAM null fields
/// are left unchanged; in CONTROLS_STATE every field the phone uses is set.
/// </summary>
public sealed record CameraControls
{
    public int? ExposureCompensation { get; init; }
    public bool? AeLock { get; init; }
    public string? ExposureMode { get; init; }
    public int? Iso { get; init; }
    public long? ExposureTimeNs { get; init; }
    public string? AwbMode { get; init; }
    public bool? AwbLock { get; init; }
    public string? FocusMode { get; init; }
    public double? FocusDistance { get; init; }
    public double? Zoom { get; init; }
    public bool? Torch { get; init; }
    public string? Antibanding { get; init; }
    public bool? Stabilization { get; init; }

    /// <summary>The values every stream starts from.</summary>
    public static CameraControls Defaults { get; } = new()
    {
        ExposureCompensation = 0,
        AeLock = false,
        ExposureMode = ControlModes.Auto,
        AwbMode = ControlModes.Auto,
        AwbLock = false,
        FocusMode = ControlModes.Auto,
        Zoom = 1,
        Torch = false,
        Antibanding = ControlModes.Auto,
        Stabilization = false,
    };

    [JsonIgnore]
    public bool IsEmpty => this == new CameraControls();

    /// <summary>These values, overridden by the fields set in <paramref name="changes"/>.</summary>
    public CameraControls With(CameraControls changes) => new()
    {
        ExposureCompensation = changes.ExposureCompensation ?? ExposureCompensation,
        AeLock = changes.AeLock ?? AeLock,
        ExposureMode = changes.ExposureMode ?? ExposureMode,
        Iso = changes.Iso ?? Iso,
        ExposureTimeNs = changes.ExposureTimeNs ?? ExposureTimeNs,
        AwbMode = changes.AwbMode ?? AwbMode,
        AwbLock = changes.AwbLock ?? AwbLock,
        FocusMode = changes.FocusMode ?? FocusMode,
        FocusDistance = changes.FocusDistance ?? FocusDistance,
        Zoom = changes.Zoom ?? Zoom,
        Torch = changes.Torch ?? Torch,
        Antibanding = changes.Antibanding ?? Antibanding,
        Stabilization = changes.Stabilization ?? Stabilization,
    };
}

/// <summary>Values of <see cref="CameraControls.ExposureMode"/>, <see cref="CameraControls.FocusMode"/> and the "auto" presets.</summary>
public static class ControlModes
{
    public const string Auto = "auto";
    public const string Manual = "manual";
}

/// <summary>What the running stream lets the PC change; null, empty or false means unavailable.</summary>
public sealed record AvailableControls(
    ExposureCompensationRange? ExposureCompensation = null,
    bool AeLock = false,
    ManualExposureRange? ManualExposure = null,
    IReadOnlyList<string>? AwbModes = null,
    bool AwbLock = false,
    FocusRange? FocusDistance = null,
    ZoomRange? Zoom = null,
    bool Torch = false,
    IReadOnlyList<string>? AntibandingModes = null,
    bool Stabilization = false);

/// <summary>Compensation in steps of <see cref="Step"/> EV.</summary>
public sealed record ExposureCompensationRange(int Min, int Max, double Step);

public sealed record ManualExposureRange(int IsoMin, int IsoMax, long ExposureTimeMinNs, long ExposureTimeMaxNs);

/// <summary>Focus distance in diopters, from 0 (infinity) to <see cref="Max"/> (closest).</summary>
public sealed record FocusRange(double Max);

public sealed record ZoomRange(double Min, double Max);

/// <summary>What the camera reported for the latest frame: the choices of auto exposure and autofocus.</summary>
public sealed record MeasuredValues(int? Iso = null, long? ExposureTimeNs = null, double? FocusDistance = null);

public sealed record ControlsState(AvailableControls Available, CameraControls Values, MeasuredValues? Measured = null);
