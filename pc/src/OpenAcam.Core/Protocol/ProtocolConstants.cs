namespace OpenAcam.Core.Protocol;

/// <summary>Constants of the wire protocol. See docs/protocol.md, which is the source of truth.</summary>
public static class ProtocolConstants
{
    public const int Version = 1;
    public const int HeaderSize = 8;
    public const int MaxPayload = 16 * 1024 * 1024;

    /// <summary>Phone-side socket for USB, as an adb forward target.</summary>
    public const string AdbSocket = "localabstract:openacam";

    /// <summary>Phone-side TLS port for WiFi.</summary>
    public const int WifiPort = 47800;

    /// <summary>DNS-SD service the phone advertises over mDNS while WiFi connections are allowed.</summary>
    public const string MdnsServiceType = "_openacam._tcp.local";

    public static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
}

public enum MessageType : byte
{
    Hello = 0x01,
    HelloAck = 0x02,
    Error = 0x03,
    GetCapabilities = 0x04,
    Capabilities = 0x05,
    StartStream = 0x06,
    StopStream = 0x07,
    StreamStarted = 0x08,
    SetControls = 0x09,
    Ping = 0x0A,
    Pong = 0x0B,
    ControlsState = 0x0C,
    StartAudio = 0x0D,
    StopAudio = 0x0E,
    VideoConfig = 0x20,
    VideoFrame = 0x21,
    RequestKeyframe = 0x22,
    AudioConfig = 0x30,
    AudioFrame = 0x31,
}

/// <summary>Flags of <see cref="MessageType.VideoFrame"/>.</summary>
[Flags]
public enum FrameFlags : byte
{
    None = 0,
    Keyframe = 0x01,
    CodecConfig = 0x02,
}

/// <summary>ERROR codes sent by the phone, plus codes the PC raises locally.</summary>
public static class ErrorCodes
{
    public const string Busy = "busy";
    public const string UnsupportedVersion = "unsupported_version";
    public const string AuthFailed = "auth_failed";
    public const string PinRequired = "pin_required";
    public const string InvalidPin = "invalid_pin";
    public const string InvalidConfig = "invalid_config";
    public const string CameraError = "camera_error";
    public const string EncoderError = "encoder_error";
    public const string MicrophoneDenied = "microphone_denied";
    public const string AudioError = "audio_error";
    public const string Internal = "internal";

    // Local to the PC.
    public const string AppNotInstalled = "app_not_installed";
    public const string InstallFailed = "install_failed";
    public const string InstallIncompatible = "install_incompatible";
    public const string ServerNotResponding = "server_not_responding";
    public const string ConnectionLost = "connection_lost";
    public const string WifiUnreachable = "wifi_unreachable";
    public const string CertificateChanged = "certificate_changed";
}

public sealed class ProtocolException(string message) : Exception(message);

/// <summary>An error reported by the phone, or a local connection failure, identified by an <see cref="ErrorCodes"/> code.</summary>
public sealed class PhoneException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
