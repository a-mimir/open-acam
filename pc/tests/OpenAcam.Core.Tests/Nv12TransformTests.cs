using OpenAcam.Core.Video;

namespace OpenAcam.Core.Tests;

public class Nv12TransformTests
{
    // Source luma (4x2):  a b c d
    //                     e f g h
    private static readonly byte[] SourceLuma = [20, 40, 60, 80, 100, 120, 140, 160];
    private const byte A = 20, B = 40, C = 60, D = 80, E = 100, F = 120, G = 140, H = 160;

    [Fact]
    public void CopiesWhenNothingChanges()
    {
        Assert.Equal(SourceLuma, Luma(Render(4, 2, rotation: 0, mirror: false), 4, 2));
    }

    [Theory]
    [InlineData(90, new byte[] { E, A, F, B, G, C, H, D })]
    [InlineData(180, new byte[] { H, G, F, E, D, C, B, A })]
    [InlineData(270, new byte[] { D, H, C, G, B, F, A, E })]
    public void RotatesClockwise(int rotation, byte[] expected)
    {
        bool sideways = rotation is 90 or 270;
        int width = sideways ? 2 : 4, height = sideways ? 4 : 2;
        Assert.Equal(expected, Luma(Render(width, height, rotation, mirror: false), width, height));
    }

    [Fact]
    public void MirrorsHorizontally()
    {
        Assert.Equal(new byte[] { D, C, B, A, H, G, F, E }, Luma(Render(4, 2, rotation: 0, mirror: true), 4, 2));
    }

    [Fact]
    public void MirrorAppliesAfterRotation()
    {
        // Rotated 90: e a / f b / g c / h d, then mirrored: a e / b f / c g / d h.
        Assert.Equal(new byte[] { A, E, B, F, C, G, D, H }, Luma(Render(2, 4, rotation: 90, mirror: true), 2, 4));
    }

    [Fact]
    public void LetterboxesWithBlackBars()
    {
        var output = Render(8, 2, rotation: 0, mirror: false); // 4x2 into 8x2: drawn 4 wide, centered
        var luma = Luma(output, 8, 2);

        Assert.Equal(new byte[] { 16, 16, A, B, C, D, 16, 16 }, luma[..8]);
        Assert.All(output[16..], value => Assert.Equal(128, value)); // neutral chroma everywhere
    }

    [Fact]
    public void DownscalesByAveraging()
    {
        using var frame = Nv12Frame.Rent(4, 2, 0, fullRange: false);
        frame.Y.Clear();
        frame.Y[0] = 200; // a single bright pixel at the top-left corner
        frame.UV.Fill(128);
        var output = new byte[2 * 2 * 3 / 2];

        Nv12Transform.Render(frame, output, 2, 2, 0, false);

        Assert.InRange(output[0], 40, 160); // blended with its neighbours, not dropped or kept as-is
    }

    [Fact]
    public void ConvertsFullRangeToVideoRange()
    {
        using var frame = Nv12Frame.Rent(2, 2, 0, fullRange: true);
        frame.Y.Fill(0);
        frame.Y[3] = 255;
        frame.UV[0] = 0;
        frame.UV[1] = 255;
        var output = new byte[6];

        Nv12Transform.Render(frame, output, 2, 2, 0, false);

        Assert.Equal(new byte[] { 16, 16, 16, 235, 16, 240 }, output);
    }

    [Fact]
    public void ConvertsEveryLevelLikeTheReferenceFormulas()
    {
        // 256 luma values per row and 128 chroma pairs covering every value: wide enough for the SIMD path.
        using var frame = Nv12Frame.Rent(256, 2, 0, fullRange: true);
        for (int i = 0; i < 256; i++)
        {
            frame.Y[i] = (byte)i;
            frame.Y[256 + i] = (byte)(255 - i);
            frame.UV[i] = (byte)i;
        }
        var output = new byte[256 * 2 * 3 / 2];

        Nv12Transform.Render(frame, output, 256, 2, 0, false);

        for (int i = 0; i < 256; i++)
        {
            Assert.Equal(16 + (i * 219 + 127) / 255, output[i]);
            Assert.Equal(16 + ((255 - i) * 219 + 127) / 255, output[256 + i]);
            Assert.Equal(128 + (int)Math.Round((i - 128) * 224 / 255.0), output[512 + i]);
        }
    }

    [Theory]
    [InlineData(70, 38, 70, 38)]   // same size: copy and SIMD paths with scalar tails
    [InlineData(70, 38, 38, 70)]   // quarter turn into the transposed size
    [InlineData(70, 38, 44, 24)]   // downscale
    [InlineData(70, 38, 120, 90)]  // upscale with bars
    [InlineData(34, 18, 30, 30)]   // bars on one axis or the other depending on rotation
    public void MatchesTheReferenceSampler(int sourceWidth, int sourceHeight, int targetWidth, int targetHeight)
    {
        var random = new Random(sourceWidth * 1000 + targetWidth);
        foreach (bool fullRange in new[] { false, true })
        {
            using var frame = Nv12Frame.Rent(sourceWidth, sourceHeight, 0, fullRange);
            random.NextBytes(frame.Data);
            foreach (int rotation in new[] { 0, 90, 180, 270 })
            {
                foreach (bool mirror in new[] { false, true })
                {
                    var output = new byte[targetWidth * targetHeight * 3 / 2];
                    Nv12Transform.Render(frame, output, targetWidth, targetHeight, rotation, mirror);

                    var expected = ReferenceRender(frame, targetWidth, targetHeight, rotation, mirror);
                    Assert.True(expected.AsSpan().SequenceEqual(output), $"rotation {rotation}, mirror {mirror}, full range {fullRange}");
                }
            }
        }
    }

    /// <summary>The straightforward per-pixel sampler the optimized paths must reproduce exactly.</summary>
    private static byte[] ReferenceRender(Nv12Frame source, int targetWidth, int targetHeight, int rotation, bool mirror)
    {
        var target = new byte[targetWidth * targetHeight * 3 / 2];
        bool sideways = rotation is 90 or 270;
        int rotatedWidth = sideways ? source.Height : source.Width;
        int rotatedHeight = sideways ? source.Width : source.Height;
        double scale = Math.Min((double)targetWidth / rotatedWidth, (double)targetHeight / rotatedHeight);
        int drawWidth = Math.Clamp((int)Math.Round(rotatedWidth * scale) & ~1, 2, targetWidth);
        int drawHeight = Math.Clamp((int)Math.Round(rotatedHeight * scale) & ~1, 2, targetHeight);
        int offsetX = (targetWidth - drawWidth) / 2 & ~1;
        int offsetY = (targetHeight - drawHeight) / 2 & ~1;
        target.AsSpan(0, targetWidth * targetHeight).Fill(16);
        target.AsSpan(targetWidth * targetHeight).Fill(128);

        Func<int, int> luma = source.FullRange ? y => 16 + (y * 219 + 127) / 255 : y => y;
        Func<int, int> chroma = source.FullRange ? c => 128 + (int)Math.Round((c - 128) * 224 / 255.0) : c => c;
        var data = source.Data.ToArray();
        Sample(data, 0, source.Width, source.Height, 1, 0, target, offsetY * targetWidth + offsetX, targetWidth, drawWidth, drawHeight, rotation, mirror, luma);
        int chromaSource = source.Width * source.Height;
        int chromaTarget = targetWidth * targetHeight + offsetY / 2 * targetWidth + offsetX;
        for (int channel = 0; channel < 2; channel++)
        {
            Sample(data, chromaSource, source.Width / 2, source.Height / 2, 2, channel, target, chromaTarget, targetWidth, drawWidth / 2, drawHeight / 2, rotation, mirror, chroma);
        }
        return target;
    }

    private static void Sample(
        byte[] source, int sourceStart, int width, int height, int step, int channel,
        byte[] target, int targetStart, int targetStride, int drawWidth, int drawHeight, int rotation, bool mirror, Func<int, int> levels)
    {
        bool swapped = rotation is 90 or 270;
        var columns = Coordinates(drawWidth, swapped ? height : width, (rotation is 90 or 180) ^ mirror);
        var rows = Coordinates(drawHeight, swapped ? width : height, rotation is 180 or 270);
        int stride = width * step;
        int At(int sx, int sy) => source[sourceStart + sy * stride + sx * step + channel];
        for (int row = 0; row < drawHeight; row++)
        {
            for (int column = 0; column < drawWidth; column++)
            {
                int x = swapped ? rows[row] : columns[column];
                int y = swapped ? columns[column] : rows[row];
                int x0 = x >> 8, fx = x & 255, y0 = y >> 8, fy = y & 255;
                int x1 = Math.Min(x0 + 1, width - 1), y1 = Math.Min(y0 + 1, height - 1);
                int upper = At(x0, y0) * (256 - fx) + At(x1, y0) * fx;
                int lower = At(x0, y1) * (256 - fx) + At(x1, y1) * fx;
                int value = (upper * (256 - fy) + lower * fy + (1 << 15)) >> 16;
                target[targetStart + row * targetStride + column * step + channel] = (byte)levels(value);
            }
        }
    }

    private static int[] Coordinates(int count, int sourceLength, bool reversed)
    {
        var coordinates = new int[count];
        double ratio = (double)sourceLength / count;
        for (int i = 0; i < count; i++)
        {
            double position = Math.Clamp((i + 0.5) * ratio - 0.5, 0, sourceLength - 1);
            if (reversed) position = sourceLength - 1 - position;
            coordinates[i] = (int)Math.Round(position * 256);
        }
        return coordinates;
    }

    private static byte[] Render(int width, int height, int rotation, bool mirror)
    {
        using var frame = Nv12Frame.Rent(4, 2, 0, fullRange: false);
        SourceLuma.CopyTo(frame.Y);
        frame.UV.Fill(128);
        var output = new byte[width * height * 3 / 2];
        Nv12Transform.Render(frame, output, width, height, rotation, mirror);
        return output;
    }

    private static byte[] Luma(byte[] nv12, int width, int height) => nv12[..(width * height)];
}
