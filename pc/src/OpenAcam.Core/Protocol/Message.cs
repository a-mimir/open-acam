using System.Buffers.Binary;

namespace OpenAcam.Core.Protocol;

public sealed record Message(MessageType Type, byte Flags, byte[] Payload)
{
    public T ReadJson<T>() => ProtocolJson.Deserialize<T>(Payload);

    public static Message Json<T>(MessageType type, T value) => new(type, 0, ProtocolJson.Serialize(value));

    public static Message Empty(MessageType type) => new(type, 0, "{}"u8.ToArray());
}

/// <summary>Reads framed messages: 8-byte big-endian header followed by the payload.</summary>
public sealed class MessageReader(Stream stream)
{
    private readonly byte[] header = new byte[ProtocolConstants.HeaderSize];

    public async ValueTask<Message> ReadAsync(CancellationToken cancellationToken)
    {
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        var (type, flags, length) = MessageCodec.ParseHeader(header);
        var payload = length == 0 ? [] : new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        return new Message(type, flags, payload);
    }
}

public static class MessageCodec
{
    public static (MessageType Type, byte Flags, int Length) ParseHeader(ReadOnlySpan<byte> header)
    {
        var length = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        if (length > ProtocolConstants.MaxPayload) throw new ProtocolException($"Invalid payload length {length}");
        return ((MessageType)header[0], header[1], (int)length);
    }

    public static byte[] Encode(Message message)
    {
        var bytes = new byte[ProtocolConstants.HeaderSize + message.Payload.Length];
        WriteHeader(bytes, message.Type, message.Flags, message.Payload.Length);
        message.Payload.CopyTo(bytes, ProtocolConstants.HeaderSize);
        return bytes;
    }

    public static void WriteHeader(Span<byte> destination, MessageType type, byte flags, int length)
    {
        if (length > ProtocolConstants.MaxPayload) throw new ProtocolException($"Payload too large: {length}");
        destination[0] = (byte)type;
        destination[1] = flags;
        destination[2] = 0;
        destination[3] = 0;
        BinaryPrimitives.WriteUInt32BigEndian(destination[4..], (uint)length);
    }

    /// <summary>Splits a VIDEO_FRAME payload into its presentation time and frame data.</summary>
    public static EncodedVideoFrame ParseVideoFrame(Message message)
    {
        if (message.Payload.Length < sizeof(long)) throw new ProtocolException("VIDEO_FRAME payload is too short");
        var ptsUs = BinaryPrimitives.ReadInt64BigEndian(message.Payload);
        return new EncodedVideoFrame(ptsUs, (FrameFlags)message.Flags, message.Payload.AsMemory(sizeof(long)));
    }

    /// <summary>Splits an AUDIO_FRAME payload into its capture time and samples.</summary>
    public static EncodedAudioFrame ParseAudioFrame(Message message)
    {
        if (message.Payload.Length < sizeof(long)) throw new ProtocolException("AUDIO_FRAME payload is too short");
        var ptsUs = BinaryPrimitives.ReadInt64BigEndian(message.Payload);
        return new EncodedAudioFrame(ptsUs, message.Payload.AsMemory(sizeof(long)));
    }
}

/// <summary>10 ms of PCM samples as received from the phone, in the format of the last <see cref="AudioConfig"/>.</summary>
public sealed record EncodedAudioFrame(long PtsUs, ReadOnlyMemory<byte> Data);

/// <summary>A compressed frame as received from the phone.</summary>
public sealed record EncodedVideoFrame(long PtsUs, FrameFlags Flags, ReadOnlyMemory<byte> Data)
{
    public bool IsKeyframe => Flags.HasFlag(FrameFlags.Keyframe);
    public bool IsCodecConfig => Flags.HasFlag(FrameFlags.CodecConfig);
}
