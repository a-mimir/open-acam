using OpenAcam.Core.Video;

namespace OpenAcam.Core.Tests;

public class Nv12ConverterTests
{
    [Theory]
    [InlineData(false, 16, 0)]   // video range black
    [InlineData(false, 235, 255)] // video range white
    [InlineData(true, 0, 0)]
    [InlineData(true, 255, 255)]
    public void ConvertsGraysForBothRanges(bool fullRange, byte luma, byte expected)
    {
        using var frame = Filled(4, 2, fullRange, luma, 128, 128);
        var bgra = new byte[4 * 4 * 2];

        Nv12Converter.ToBgra(frame, bgra, 16);

        for (int pixel = 0; pixel < 8; pixel++)
        {
            Assert.Equal(new[] { expected, expected, expected, (byte)255 }, bgra[(pixel * 4)..(pixel * 4 + 4)]);
        }
    }

    [Fact]
    public void ConvertsSaturatedRed()
    {
        // Full-range BT.601 red: Y=76, Cb=85, Cr=255.
        using var frame = Filled(2, 2, fullRange: true, luma: 76, cb: 85, cr: 255);
        var bgra = new byte[2 * 4 * 2];

        Nv12Converter.ToBgra(frame, bgra, 8);

        Assert.InRange(bgra[2], 250, 255); // R
        Assert.InRange(bgra[1], 0, 5);     // G
        Assert.InRange(bgra[0], 0, 5);     // B
    }

    [Fact]
    public void BgraRoundTripStaysClose()
    {
        var bgra = new byte[4 * 4 * 2];
        for (int i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = 40;
            bgra[i + 1] = 160;
            bgra[i + 2] = 220;
            bgra[i + 3] = 255;
        }
        using var frame = Nv12Frame.Rent(4, 2, 0, fullRange: true);
        var back = new byte[bgra.Length];

        Nv12Converter.FromBgra(bgra, 16, frame);
        Nv12Converter.ToBgra(frame, back, 16);

        for (int i = 0; i < bgra.Length; i++) Assert.InRange(back[i] - bgra[i], -3, 3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SimdRowsMatchTheScalarFormula(bool fullRange)
    {
        // 34 columns: four 8-pixel SIMD blocks and a scalar tail on each row.
        const int Width = 34, Height = 4;
        using var frame = Nv12Frame.Rent(Width, Height, 0, fullRange);
        new Random(7).NextBytes(frame.Data);
        var bgra = new byte[Width * 4 * Height];

        Nv12Converter.ToBgra(frame, bgra, Width * 4);

        for (int row = 0; row < Height; row++)
        {
            for (int col = 0; col < Width; col++)
            {
                int chroma = row / 2 * Width + (col & ~1);
                var expected = Reference(frame.Y[row * Width + col], frame.UV[chroma], frame.UV[chroma + 1], fullRange);
                int pixel = (row * Width + col) * 4;
                Assert.Equal(expected, bgra[pixel..(pixel + 4)]);
            }
        }
    }

    [Fact]
    public void HalfSizeAveragesFourPixels()
    {
        // 36x4 source: 18 output columns (two SIMD blocks and a tail) and 2 rows.
        const int Width = 36, Height = 4;
        using var frame = Nv12Frame.Rent(Width, Height, 0, fullRange: true);
        new Random(3).NextBytes(frame.Data);
        int outWidth = Width / 2, stride = outWidth * 4 + 8; // padded rows must work too
        var bgra = new byte[stride * Height / 2];

        Nv12Converter.ToBgraHalf(frame, bgra, stride);

        var y = frame.Y.ToArray();
        for (int row = 0; row < Height / 2; row++)
        {
            for (int col = 0; col < outWidth; col++)
            {
                int top = row * 2 * Width + col * 2, bottom = top + Width;
                int left = (y[top] + y[bottom] + 1) >> 1, right = (y[top + 1] + y[bottom + 1] + 1) >> 1;
                int chroma = row * Width + col * 2;
                var expected = Reference((left + right + 1) >> 1, frame.UV[chroma], frame.UV[chroma + 1], fullRange: true);
                int pixel = row * stride + col * 4;
                Assert.Equal(expected, bgra[pixel..(pixel + 4)]);
            }
        }
    }

    [Fact]
    public void RejectsOddSizes()
    {
        Assert.Throws<ArgumentException>(() => Nv12Frame.Rent(3, 2, 0, false));
    }

    /// <summary>BT.601 in 8-bit fixed point, the formula both conversion paths implement.</summary>
    private static byte[] Reference(int y, int cb, int cr, bool fullRange)
    {
        int u = cb - 128, v = cr - 128;
        int luma = fullRange ? y * 256 + 128 : (y - 16) * 298 + 128;
        int r = fullRange ? luma + 359 * v : luma + 409 * v;
        int g = fullRange ? luma - 88 * u - 183 * v : luma - 100 * u - 208 * v;
        int b = fullRange ? luma + 454 * u : luma + 516 * u;
        static byte Clamp(int value) => (byte)Math.Clamp(value >> 8, 0, 255);
        return [Clamp(b), Clamp(g), Clamp(r), 255];
    }

    private static Nv12Frame Filled(int width, int height, bool fullRange, byte luma, byte cb, byte cr)
    {
        var frame = Nv12Frame.Rent(width, height, 0, fullRange);
        frame.Y.Fill(luma);
        var uv = frame.UV;
        for (int i = 0; i < uv.Length; i += 2)
        {
            uv[i] = cb;
            uv[i + 1] = cr;
        }
        return frame;
    }
}
