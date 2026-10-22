using System.Buffers.Binary;

namespace OpenAcam.Shared;

/// <summary>
/// Contract between the OpenACam app and the virtual camera media source, which Windows loads inside the
/// Frame Server service. The app hosts a named pipe; each media source instance that streams connects to it,
/// sends the format the consuming app selected, and receives NV12 frames already transformed to that format.
/// Compiled into both projects (linked file). Little-endian: both ends run on the same machine.
/// </summary>
internal static class VirtualCameraChannel
{
    public const string PipeName = "OpenAcam.VirtualCamera.v1";

    /// <summary>CLSID of the media source activator registered with regsvr32.</summary>
    public const string ActivatorClsid = "4316c544-a356-4c2a-addc-df746bbef8ed";

    /// <summary>Name shown by camera apps. A brand, so it is the same in every language.</summary>
    public const string FriendlyName = "OpenACam";

    public const int FormatMessageSize = 20;
    public const int FrameHeaderSize = 28;
    public const int MaxFrameBytes = 64 * 1024 * 1024;

    private const uint FormatMagic = 0x5246414F; // "OAFR"
    private const uint FrameMagic = 0x4656414F; // "OAVF"

    /// <summary>Formats offered to camera apps, the first being the default. All NV12, video range 16-235.</summary>
    public static readonly VideoFormat[] Formats =
    [
        new(1280, 720, 30),
        new(1280, 720, 60),
        new(1920, 1080, 30),
        new(640, 480, 30),
        new(640, 360, 30),
    ];

    public static int Nv12Size(int width, int height) => width * height * 3 / 2;

    /// <summary>Media source → app. A zero format means the consuming app stopped streaming.</summary>
    public static void WriteFormat(Span<byte> destination, VideoFormat format)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(destination, FormatMagic);
        BinaryPrimitives.WriteInt32LittleEndian(destination[4..], format.Width);
        BinaryPrimitives.WriteInt32LittleEndian(destination[8..], format.Height);
        BinaryPrimitives.WriteInt32LittleEndian(destination[12..], format.Fps);
        BinaryPrimitives.WriteInt32LittleEndian(destination[16..], 0);
    }

    public static bool TryReadFormat(ReadOnlySpan<byte> source, out VideoFormat format)
    {
        format = default;
        if (source.Length < FormatMessageSize || BinaryPrimitives.ReadUInt32LittleEndian(source) != FormatMagic) return false;
        format = new VideoFormat(
            BinaryPrimitives.ReadInt32LittleEndian(source[4..]),
            BinaryPrimitives.ReadInt32LittleEndian(source[8..]),
            BinaryPrimitives.ReadInt32LittleEndian(source[12..]));
        return format.IsEmpty || format.IsValid;
    }

    /// <summary>App → media source, followed by <paramref name="length"/> bytes of tightly packed NV12.</summary>
    public static void WriteFrameHeader(Span<byte> destination, int width, int height, long timestamp, int length)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(destination, FrameMagic);
        BinaryPrimitives.WriteInt32LittleEndian(destination[4..], width);
        BinaryPrimitives.WriteInt32LittleEndian(destination[8..], height);
        BinaryPrimitives.WriteInt32LittleEndian(destination[12..], 0);
        BinaryPrimitives.WriteInt64LittleEndian(destination[16..], timestamp);
        BinaryPrimitives.WriteInt32LittleEndian(destination[24..], length);
    }

    public static bool TryReadFrameHeader(ReadOnlySpan<byte> source, out int width, out int height, out int length)
    {
        width = height = length = 0;
        if (source.Length < FrameHeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(source) != FrameMagic) return false;
        width = BinaryPrimitives.ReadInt32LittleEndian(source[4..]);
        height = BinaryPrimitives.ReadInt32LittleEndian(source[8..]);
        length = BinaryPrimitives.ReadInt32LittleEndian(source[24..]);
        return new VideoFormat(width, height, 1).IsValid && length == Nv12Size(width, height) && length <= MaxFrameBytes;
    }
}

internal readonly record struct VideoFormat(int Width, int Height, int Fps)
{
    public bool IsEmpty => Width == 0 && Height == 0;

    public bool IsValid => Width is > 0 and <= 8192 && Height is > 0 and <= 8192 && Width % 2 == 0 && Height % 2 == 0 && Fps > 0;
}
