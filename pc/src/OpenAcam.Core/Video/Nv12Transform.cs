namespace OpenAcam.Core.Video;

/// <summary>
/// Renders an NV12 frame into an NV12 buffer of any size: clockwise rotation (0/90/180/270), horizontal mirror
/// (applied after rotation, like the preview), aspect-preserving fit with black bars and bilinear sampling.
/// The output is always video range (16-235), which is what virtual camera consumers expect.
/// </summary>
public static class Nv12Transform
{
    private const int FixedOne = 256;
    private const int ParallelRowThreshold = 240;
    private const byte BlackLuma = 16;
    private const byte NeutralChroma = 128;

    public static unsafe void Render(Nv12Frame source, Span<byte> target, int targetWidth, int targetHeight, int rotation, bool mirror)
    {
        if (targetWidth <= 0 || targetHeight <= 0 || targetWidth % 2 != 0 || targetHeight % 2 != 0)
        {
            throw new ArgumentException($"Invalid NV12 target size {targetWidth}x{targetHeight}");
        }
        if (target.Length < targetWidth * targetHeight * 3 / 2) throw new ArgumentException("Target buffer is too small");
        rotation = (rotation % 360 + 360) % 360;
        if (rotation % 90 != 0) throw new ArgumentException($"Rotation must be a multiple of 90, not {rotation}");

        var levels = source.FullRange ? RangeTables.FullToVideo : null;
        if (rotation == 0 && !mirror && source.Width == targetWidth && source.Height == targetHeight)
        {
            source.Data.CopyTo(target);
            if (levels is not null) levels.Apply(target[..(targetWidth * targetHeight * 3 / 2)], targetWidth * targetHeight);
            return;
        }

        bool sideways = rotation is 90 or 270;
        int rotatedWidth = sideways ? source.Height : source.Width;
        int rotatedHeight = sideways ? source.Width : source.Height;
        double scale = Math.Min((double)targetWidth / rotatedWidth, (double)targetHeight / rotatedHeight);
        int drawWidth = Math.Clamp((int)Math.Round(rotatedWidth * scale) & ~1, 2, targetWidth);
        int drawHeight = Math.Clamp((int)Math.Round(rotatedHeight * scale) & ~1, 2, targetHeight);
        int offsetX = (targetWidth - drawWidth) / 2 & ~1;
        int offsetY = (targetHeight - drawHeight) / 2 & ~1;

        var lumaTarget = target[..(targetWidth * targetHeight)];
        var chromaTarget = target.Slice(targetWidth * targetHeight, targetWidth * targetHeight / 2);
        if (drawWidth < targetWidth || drawHeight < targetHeight)
        {
            lumaTarget.Fill(BlackLuma);
            chromaTarget.Fill(NeutralChroma);
        }

        var luma = new Plane(source.Width, source.Height, 1);
        var chroma = new Plane(source.Width / 2, source.Height / 2, 2);
        var lumaMap = new AxisMap(luma, drawWidth, drawHeight, rotation, mirror);
        var chromaMap = new AxisMap(chroma, drawWidth / 2, drawHeight / 2, rotation, mirror);
        var lumaLevels = levels?.Luma ?? RangeTables.Identity;
        var chromaLevels = levels?.Chroma ?? RangeTables.Identity;

        fixed (byte* sourceData = source.Data)
        fixed (byte* targetData = target)
        fixed (byte* lumaLut = lumaLevels)
        fixed (byte* chromaLut = chromaLevels)
        {
            byte* sourceLuma = sourceData;
            byte* sourceChroma = sourceData + source.Width * source.Height;
            byte* targetLuma = targetData + offsetY * targetWidth + offsetX;
            byte* targetChroma = targetData + targetWidth * targetHeight + offsetY / 2 * targetWidth + offsetX;
            byte* lumaTable = lumaLut;
            byte* chromaTable = chromaLut;
            int width = targetWidth;

            RenderRows(drawHeight, row => lumaMap.RenderRow(sourceLuma, targetLuma + row * width, row, 0, lumaTable));
            RenderRows(drawHeight / 2, row =>
            {
                byte* line = targetChroma + row * width;
                chromaMap.RenderRow(sourceChroma, line, row, 0, chromaTable);
                chromaMap.RenderRow(sourceChroma, line, row, 1, chromaTable);
            });
        }
    }

    private static void RenderRows(int rows, Action<int> renderRow)
    {
        if (rows < ParallelRowThreshold)
        {
            for (int row = 0; row < rows; row++) renderRow(row);
        }
        else
        {
            Parallel.For(0, rows, renderRow);
        }
    }

    /// <summary>A source plane; <see cref="Step"/> is 2 for the interleaved UV plane.</summary>
    private readonly record struct Plane(int Width, int Height, int Step);

    /// <summary>
    /// Fixed-point source coordinates per output column and per output row. With a 90/270 rotation the
    /// column drives the source Y axis and the row drives the source X axis.
    /// </summary>
    private sealed class AxisMap
    {
        private readonly Plane plane;
        private readonly bool swapped;
        private readonly int[] columns;
        private readonly int[] rows;

        public AxisMap(Plane plane, int drawWidth, int drawHeight, int rotation, bool mirror)
        {
            this.plane = plane;
            swapped = rotation is 90 or 270;
            int rotatedWidth = swapped ? plane.Height : plane.Width;
            int rotatedHeight = swapped ? plane.Width : plane.Height;
            // Which source axis each output axis reads, and whether it runs backwards.
            bool columnsReversed = rotation is 90 or 180;
            bool rowsReversed = rotation is 180 or 270;
            columns = Build(drawWidth, rotatedWidth, columnsReversed ^ mirror);
            rows = Build(drawHeight, rotatedHeight, rowsReversed);
        }

        public unsafe void RenderRow(byte* source, byte* target, int row, int channel, byte* levels)
        {
            int stride = plane.Width * plane.Step;
            int maxX = plane.Width - 1;
            int maxY = plane.Height - 1;
            int rowCoordinate = rows[row];
            for (int column = 0; column < columns.Length; column++)
            {
                int x = swapped ? rowCoordinate : columns[column];
                int y = swapped ? columns[column] : rowCoordinate;
                int x0 = x >> 8, fx = x & (FixedOne - 1);
                int y0 = y >> 8, fy = y & (FixedOne - 1);
                int x1 = Math.Min(x0 + 1, maxX);
                int y1 = Math.Min(y0 + 1, maxY);
                byte* top = source + y0 * stride + channel;
                byte* bottom = source + y1 * stride + channel;
                int upper = top[x0 * plane.Step] * (FixedOne - fx) + top[x1 * plane.Step] * fx;
                int lower = bottom[x0 * plane.Step] * (FixedOne - fx) + bottom[x1 * plane.Step] * fx;
                int value = (upper * (FixedOne - fy) + lower * fy + (1 << 15)) >> 16;
                target[column * plane.Step + channel] = levels[value];
            }
        }

        /// <summary>Maps each of <paramref name="count"/> output pixels to the center of its source pixel span.</summary>
        private static int[] Build(int count, int sourceLength, bool reversed)
        {
            var coordinates = new int[count];
            double ratio = (double)sourceLength / count;
            double max = sourceLength - 1;
            for (int i = 0; i < count; i++)
            {
                double position = Math.Clamp((i + 0.5) * ratio - 0.5, 0, max);
                if (reversed) position = max - position;
                coordinates[i] = (int)Math.Round(position * FixedOne);
            }
            return coordinates;
        }
    }

    /// <summary>Lookup tables converting full-range YCbCr (JPEG) to video range (16-235 luma, 16-240 chroma).</summary>
    private sealed class RangeTables
    {
        public static readonly byte[] Identity = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();

        public static readonly RangeTables FullToVideo = new(
            Enumerable.Range(0, 256).Select(y => (byte)(16 + (y * 219 + 127) / 255)).ToArray(),
            Enumerable.Range(0, 256).Select(c => (byte)(128 + (int)Math.Round((c - 128) * 224 / 255.0))).ToArray());

        private RangeTables(byte[] luma, byte[] chroma)
        {
            Luma = luma;
            Chroma = chroma;
        }

        public byte[] Luma { get; }

        public byte[] Chroma { get; }

        public void Apply(Span<byte> nv12, int lumaLength)
        {
            var y = nv12[..lumaLength];
            for (int i = 0; i < y.Length; i++) y[i] = Luma[y[i]];
            var uv = nv12[lumaLength..];
            for (int i = 0; i < uv.Length; i++) uv[i] = Chroma[uv[i]];
        }
    }
}
