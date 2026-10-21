using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenAcam.Core.Protocol;

namespace OpenAcam.App.Settings;

/// <summary>User choices restored on the next start.</summary>
public sealed record AppSettings
{
    public string Language { get; init; } = "system";
    public string? CameraId { get; init; }
    public int Width { get; init; } = 1280;
    public int Height { get; init; } = 720;
    public int Fps { get; init; } = 30;
    public VideoCodec Codec { get; init; } = VideoCodec.Mjpeg;
    public int JpegQuality { get; init; } = 85;
    public int BitrateMbps { get; init; } = 10;
    public int Rotation { get; init; }
    public bool Mirror { get; init; }
}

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
