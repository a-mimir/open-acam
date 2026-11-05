using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace OpenAcam.Core.Protocol;

/// <summary>JSON payloads of control messages, using source generation so it works trimmed and AOT-compiled.</summary>
public static class ProtocolJson
{
    public static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, TypeInfo<T>());

    public static T Deserialize<T>(ReadOnlySpan<byte> json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, TypeInfo<T>())
                ?? throw new ProtocolException($"Empty {typeof(T).Name} payload");
        }
        catch (JsonException e)
        {
            throw new ProtocolException($"Malformed {typeof(T).Name} payload: {e.Message}");
        }
    }

    private static JsonTypeInfo<T> TypeInfo<T>() =>
        ProtocolJsonContext.Default.GetTypeInfo(typeof(T)) as JsonTypeInfo<T>
        ?? throw new InvalidOperationException($"{typeof(T).Name} is not a protocol message");
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(HelloRequest))]
[JsonSerializable(typeof(HelloAck))]
[JsonSerializable(typeof(ErrorMessage))]
[JsonSerializable(typeof(PingMessage))]
[JsonSerializable(typeof(Capabilities))]
[JsonSerializable(typeof(StreamConfig))]
[JsonSerializable(typeof(VideoConfig))]
[JsonSerializable(typeof(CameraControls))]
[JsonSerializable(typeof(ControlsState))]
[JsonSerializable(typeof(AudioRequest))]
[JsonSerializable(typeof(AudioConfig))]
internal sealed partial class ProtocolJsonContext : JsonSerializerContext;
