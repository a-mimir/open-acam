namespace OpenAcam.Core.Video;

/// <summary>NV12 ↔ BGRA conversion with BT.601 coefficients (what phone cameras produce).</summary>
public static class Nv12Converter
{
    private const int ParallelRowThreshold = 360;

    /// <summary>Writes opaque BGRA pixels into <paramref name="destination"/> (<paramref name="stride"/> bytes per row).</summary>
    public static unsafe void ToBgra(Nv12Frame frame, Span<byte> destination, int stride)
    {
        if (stride < frame.Width * 4 || destination.Length < stride * frame.Height)
        {
            throw new ArgumentException("Destination is too small for the frame");
        }
        int width = frame.Width;
        int height = frame.Height;
        bool fullRange = frame.FullRange;
        fixed (byte* source = frame.Data)
        fixed (byte* target = destination)
        {
            byte* y = source;
            byte* uv = source + width * height;
            byte* bgra = target;
            int rowPairs = height / 2;
            if (height < ParallelRowThreshold)
            {
                for (int pair = 0; pair < rowPairs; pair++) ConvertRowPair(y, uv, bgra, width, stride, pair, fullRange);
            }
            else
            {
                Parallel.For(0, rowPairs, pair => ConvertRowPair(y, uv, bgra, width, stride, pair, fullRange));
            }
        }
    }

    /// <summary>Converts BGRA pixels to a full-range NV12 frame.</summary>
    public static void FromBgra(ReadOnlySpan<byte> source, int stride, Nv12Frame frame)
    {
        int width = frame.Width;
        int height = frame.Height;
        var yPlane = frame.Y;
        var uvPlane = frame.UV;
        for (int row = 0; row < height; row++)
        {
            var line = source.Slice(row * stride, width * 4);
            for (int col = 0; col < width; col++)
            {
                int b = line[col * 4], g = line[col * 4 + 1], r = line[col * 4 + 2];
                yPlane[row * width + col] = Clamp((77 * r + 150 * g + 29 * b + 128) >> 8);
                if (row % 2 == 0 && col % 2 == 0)
                {
                    int index = row / 2 * width + col;
                    uvPlane[index] = Clamp(((-43 * r - 85 * g + 128 * b + 128) >> 8) + 128);
                    uvPlane[index + 1] = Clamp(((128 * r - 107 * g - 21 * b + 128) >> 8) + 128);
                }
            }
        }
    }

    private static unsafe void ConvertRowPair(byte* y, byte* uv, byte* bgra, int width, int stride, int pair, bool fullRange)
    {
        byte* uvRow = uv + pair * width;
        for (int rowInPair = 0; rowInPair < 2; rowInPair++)
        {
            int row = pair * 2 + rowInPair;
            byte* yRow = y + row * width;
            byte* output = bgra + row * stride;
            for (int col = 0; col < width; col++)
            {
                int u = uvRow[col & ~1] - 128;
                int v = uvRow[(col & ~1) + 1] - 128;
                int r, g, b;
                if (fullRange)
                {
                    int luma = yRow[col] << 8;
                    r = (luma + 359 * v + 128) >> 8;
                    g = (luma - 88 * u - 183 * v + 128) >> 8;
                    b = (luma + 454 * u + 128) >> 8;
                }
                else
                {
                    int luma = 298 * (yRow[col] - 16);
                    r = (luma + 409 * v + 128) >> 8;
                    g = (luma - 100 * u - 208 * v + 128) >> 8;
                    b = (luma + 516 * u + 128) >> 8;
                }
                output[col * 4] = Clamp(b);
                output[col * 4 + 1] = Clamp(g);
                output[col * 4 + 2] = Clamp(r);
                output[col * 4 + 3] = 255;
            }
        }
    }

    private static byte Clamp(int value) => (byte)Math.Clamp(value, 0, 255);
}
