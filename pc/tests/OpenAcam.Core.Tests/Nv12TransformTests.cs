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
