using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenAcam.Core.Protocol;

namespace OpenAcam.App.Settings;

/// <summary>User choices restored on the next start.</summary>
/// <remarks>
/// Setters rather than init: source-generated JSON assigns init-only properties in an object initializer, so
/// a property missing from an older settings file would get default(T) instead of the default below.
/// </remarks>
public sealed record AppSettings
{
    public string Language { get; set; } = "system";
    public string? CameraId { get; set; }
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
    public int Fps { get; set; } = 30;
    /// <summary>MJPEG by default over USB (best quality), H.264 over WiFi (lighter).</summary>
    public VideoCodec UsbCodec { get; set; } = VideoCodec.Mjpeg;
    public VideoCodec WifiCodec { get; set; } = VideoCodec.H264;
    public int JpegQuality { get; set; } = 85;
    public int BitrateMbps { get; set; } = 10;
    public int Rotation { get; set; }
    public bool Mirror { get; set; }
    public IReadOnlyList<PairedPhone> PairedPhones { get; set; } = [];
    public bool AudioEnabled { get; set; }
    /// <summary>
    /// Core Audio endpoint id of the playback device. Null picks one: the virtual cable, when there is one.
    /// <see cref="SystemDefaultAudioDevice"/> is the system default device, chosen by the user.
    /// </summary>
    public string? AudioDeviceId { get; set; }
    public bool NoiseSuppression { get; set; } = true;
    /// <summary>Camera controls per phone and camera (see <see cref="ControlsKey"/>), restored when a stream starts.</summary>
    public IReadOnlyDictionary<string, CameraControls> Controls { get; set; } = new Dictionary<string, CameraControls>();

    public const string SystemDefaultAudioDevice = "default";

    public static string ControlsKey(string phone, string cameraId) => $"{phone}/{cameraId}";
}

/// <summary>A phone paired over WiFi (docs/protocol.md "WiFi pairing").</summary>
/// <param name="Fingerprint">SHA-256 of the phone's TLS certificate, pinned for later connections.</param>
/// <param name="Token">Authenticates this PC to the phone; null once the phone has forgotten this PC.</param>
/// <param name="LastAddress">Where the phone was last reached. It is listed there, and asked directly when browsing.</param>
public sealed record PairedPhone(string PhoneId, string Name, string Fingerprint, string? Token, string? LastAddress);

/// <summary>Reads and writes %APPDATA%\OpenAcam\settings.json.</summary>
public sealed class SettingsStore
{
    private readonly string path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenAcam", "settings.json");

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(path)) return new AppSettings();
            // ReadAllText strips a UTF-8 BOM, which editors such as Notepad may add.
            return JsonSerializer.Deserialize(File.ReadAllText(path), SettingsJsonContext.Default.AppSettings) ?? new AppSettings();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Ignoring unreadable settings: {e.Message}");
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(settings, SettingsJsonContext.Default.AppSettings));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Cannot save settings: {e.Message}");
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;
