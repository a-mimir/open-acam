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

    [Fact]
    public void RejectsOddSizes()
    {
        Assert.Throws<ArgumentException>(() => Nv12Frame.Rent(3, 2, 0, false));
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
