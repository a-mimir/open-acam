using System.Buffers;

namespace OpenAcam.Core.Video;

/// <summary>
/// A decoded frame in NV12: a full-resolution Y plane followed by an interleaved half-resolution UV plane,
/// both tightly packed (stride = width). The buffer is pooled: dispose the frame when done with it.
/// </summary>
public sealed class Nv12Frame : IDisposable
{
    private byte[]? buffer;

    private Nv12Frame(int width, int height, long ptsUs, bool fullRange, byte[] buffer)
    {
        Width = width;
        Height = height;
        PtsUs = ptsUs;
        FullRange = fullRange;
        this.buffer = buffer;
    }

    public int Width { get; }

    public int Height { get; }

    public long PtsUs { get; }

    /// <summary>True for full-range YCbCr (JPEG); false for video range 16-235 (usual for H.264).</summary>
    public bool FullRange { get; }

    public int Length => Width * Height * 3 / 2;

    public Span<byte> Data => Buffer.AsSpan(0, Length);

    public Span<byte> Y => Buffer.AsSpan(0, Width * Height);

    public Span<byte> UV => Buffer.AsSpan(Width * Height, Width * Height / 2);

    private byte[] Buffer => buffer ?? throw new ObjectDisposedException(nameof(Nv12Frame));

    /// <param name="width">Must be even, like <paramref name="height"/>.</param>
    public static Nv12Frame Rent(int width, int height, long ptsUs, bool fullRange)
    {
        if (width <= 0 || height <= 0 || width % 2 != 0 || height % 2 != 0)
        {
            throw new ArgumentException($"Invalid NV12 size {width}x{height}");
        }
        return new Nv12Frame(width, height, ptsUs, fullRange, ArrayPool<byte>.Shared.Rent(width * height * 3 / 2));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref buffer, null) is { } rented) ArrayPool<byte>.Shared.Return(rented);
    }
}

/// <summary>Decodes one codec's frames to NV12. Instances are used from a single thread.</summary>
public interface IVideoDecoder : IDisposable
{
    /// <summary>Returns the decoded frame, or null when the decoder needs more data (codec config, warm-up).</summary>
    Nv12Frame? Decode(Protocol.EncodedVideoFrame frame);
}
