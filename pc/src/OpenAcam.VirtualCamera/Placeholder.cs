namespace OpenAcam.VirtualCamera;

/// <summary>
/// The frame shown while no video arrives: a dark background with a camera glyph. It has no text,
/// so there is nothing to translate.
/// </summary>
internal static class Placeholder
{
    private const byte Background = 40;
    private const byte Glyph = 150;
    private const byte NeutralChroma = 128;

    public static byte[] Create(int width, int height)
    {
        var frame = new byte[VirtualCameraChannel.Nv12Size(width, height)];
        var luma = frame.AsSpan(0, width * height);
        luma.Fill(Background);
        frame.AsSpan(width * height).Fill(NeutralChroma);

        // Camera body: a rounded rectangle 1/4 of the height tall, with a lens cut out of it.
        double unit = height / 16.0;
        double centerX = width / 2.0, centerY = height / 2.0;
        double halfWidth = unit * 3, halfHeight = unit * 2, corner = unit * 0.6;
        double lensRadius = unit * 1.2, ringRadius = unit * 0.7;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                double dx = x + 0.5 - centerX, dy = y + 0.5 - centerY;
                bool body = InRoundedRect(dx, dy + unit * 0.3, halfWidth, halfHeight, corner)
                    || InRoundedRect(dx, dy + unit * 2.6, unit * 1.1, unit * 0.5, unit * 0.2); // viewfinder bump
                if (!body) continue;
                double distance = Math.Sqrt(dx * dx + (dy + unit * 0.3) * (dy + unit * 0.3));
                bool lens = distance < lensRadius && distance > ringRadius;
                luma[y * width + x] = lens ? Background : Glyph;
            }
        }
        return frame;
    }

    private static bool InRoundedRect(double dx, double dy, double halfWidth, double halfHeight, double corner)
    {
        double ax = Math.Abs(dx), ay = Math.Abs(dy);
        if (ax > halfWidth || ay > halfHeight) return false;
        double cx = ax - (halfWidth - corner), cy = ay - (halfHeight - corner);
        return cx <= 0 || cy <= 0 || cx * cx + cy * cy <= corner * corner;
    }
}

internal static class Nv12Copy
{
    /// <summary>Copies a tightly packed NV12 frame to a destination with <paramref name="destinationPitch"/> bytes per row.</summary>
    public static unsafe void Rows(byte* source, int sourcePitch, byte* destination, int destinationPitch, int width, int height)
    {
        if (sourcePitch == destinationPitch)
        {
            Buffer.MemoryCopy(source, destination, (long)destinationPitch * height * 3 / 2, (long)sourcePitch * height * 3 / 2);
            return;
        }
        for (int row = 0; row < height * 3 / 2; row++)
        {
            Buffer.MemoryCopy(source + row * sourcePitch, destination + row * destinationPitch, destinationPitch, width);
        }
    }
}
