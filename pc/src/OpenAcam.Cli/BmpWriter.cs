using System.Buffers.Binary;
using OpenAcam.Core.Video;

namespace OpenAcam.Cli;

/// <summary>Writes a frame as a 32-bit top-down BMP, which every image viewer opens.</summary>
internal static class BmpWriter
{
    private const int FileHeaderSize = 14;
    private const int InfoHeaderSize = 40;

    public static void Write(string path, Nv12Frame frame)
    {
        int stride = frame.Width * 4;
        int pixelBytes = stride * frame.Height;
        var bytes = new byte[FileHeaderSize + InfoHeaderSize + pixelBytes];
        var span = bytes.AsSpan();

        span[0] = (byte)'B';
        span[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(span[2..], bytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(span[10..], FileHeaderSize + InfoHeaderSize);

        var info = span[FileHeaderSize..];
        BinaryPrimitives.WriteInt32LittleEndian(info, InfoHeaderSize);
        BinaryPrimitives.WriteInt32LittleEndian(info[4..], frame.Width);
        BinaryPrimitives.WriteInt32LittleEndian(info[8..], -frame.Height); // negative height: rows go top to bottom
        BinaryPrimitives.WriteInt16LittleEndian(info[12..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(info[14..], 32);
        BinaryPrimitives.WriteInt32LittleEndian(info[20..], pixelBytes);

        Nv12Converter.ToBgra(frame, span[(FileHeaderSize + InfoHeaderSize)..], stride);
        File.WriteAllBytes(path, bytes);
    }
}
