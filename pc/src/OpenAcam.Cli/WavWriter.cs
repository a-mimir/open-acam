using System.Buffers.Binary;
using System.Text;

namespace OpenAcam.Cli;

/// <summary>Writes 16-bit PCM to a WAV file; the sizes in the header are filled in on dispose.</summary>
internal sealed class WavWriter : IDisposable
{
    private const int HeaderSize = 44;
    private readonly FileStream file;
    private long dataBytes;

    public WavWriter(string path, int sampleRate, int channels)
    {
        file = File.Create(path);
        Span<byte> header = stackalloc byte[HeaderSize];
        Encoding.ASCII.GetBytes("RIFF", header);
        Encoding.ASCII.GetBytes("WAVEfmt ", header[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(header[20..], 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(header[22..], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], sampleRate * channels * 2);
        BinaryPrimitives.WriteInt16LittleEndian(header[32..], (short)(channels * 2));
        BinaryPrimitives.WriteInt16LittleEndian(header[34..], 16);
        Encoding.ASCII.GetBytes("data", header[36..]);
        file.Write(header);
    }

    public void Write(ReadOnlySpan<byte> samples)
    {
        file.Write(samples);
        dataBytes += samples.Length;
    }

    public void Dispose()
    {
        Span<byte> size = stackalloc byte[4];
        file.Position = 4;
        BinaryPrimitives.WriteInt32LittleEndian(size, (int)(HeaderSize - 8 + dataBytes));
        file.Write(size);
        file.Position = 40;
        BinaryPrimitives.WriteInt32LittleEndian(size, (int)dataBytes);
        file.Write(size);
        file.Dispose();
    }
}
