using System.Buffers;
using System.Runtime.Intrinsics;

namespace OpenAcam.Core.Video;

/// <summary>
/// Renders an NV12 frame into an NV12 buffer of any size: clockwise rotation (0/90/180/270), horizontal mirror
/// (applied after rotation, like the preview), aspect-preserving fit with black bars and bilinear sampling.
/// The output is always video range (16-235), which is what virtual camera consumers expect.
/// </summary>
/// <remarks>
/// Runs on the calling thread: per-frame work spread over the thread pool cost far more CPU in spinning
/// workers than it saved. Same-size output without a quarter turn (the usual case) only moves rows and
/// bytes with SIMD; the bilinear path blends source rows with SIMD and gives the same values bit for bit.
/// </remarks>
public static class Nv12Transform
{
    private const int FixedOne = 256;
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

        var lumaLevels = source.FullRange ? Levels.Luma : null;
        var chromaLevels = source.FullRange ? Levels.Chroma : null;
        bool sideways = rotation is 90 or 270;

        fixed (byte* sourceData = source.Data)
        fixed (byte* targetData = target)
        {
            byte* sourceChroma = sourceData + source.Width * source.Height;
            byte* targetChroma = targetData + targetWidth * targetHeight;
            if (!sideways && source.Width == targetWidth && source.Height == targetHeight)
            {
                // No resampling: rows are copied, flipped or reversed (what the bilinear path computes as well).
                bool flipRows = rotation == 180;
                bool reverseRows = (rotation == 180) ^ mirror;
                CopyPlane(sourceData, targetData, targetWidth, targetHeight, pairs: false, flipRows, reverseRows, lumaLevels);
                CopyPlane(sourceChroma, targetChroma, targetWidth, targetHeight / 2, pairs: true, flipRows, reverseRows, chromaLevels);
                return;
            }

            int rotatedWidth = sideways ? source.Height : source.Width;
            int rotatedHeight = sideways ? source.Width : source.Height;
            double scale = Math.Min((double)targetWidth / rotatedWidth, (double)targetHeight / rotatedHeight);
            int drawWidth = Math.Clamp((int)Math.Round(rotatedWidth * scale) & ~1, 2, targetWidth);
            int drawHeight = Math.Clamp((int)Math.Round(rotatedHeight * scale) & ~1, 2, targetHeight);
            int offsetX = (targetWidth - drawWidth) / 2 & ~1;
            int offsetY = (targetHeight - drawHeight) / 2 & ~1;
            if (drawWidth < targetWidth || drawHeight < targetHeight)
            {
                target[..(targetWidth * targetHeight)].Fill(BlackLuma);
                target.Slice(targetWidth * targetHeight, targetWidth * targetHeight / 2).Fill(NeutralChroma);
            }

            Resample(
                sourceData,
                new Plane(source.Width, source.Height, 1),
                targetData + offsetY * targetWidth + offsetX,
                targetWidth,
                drawWidth,
                drawHeight,
                rotation,
                mirror,
                lumaLevels);
            Resample(
                sourceChroma,
                new Plane(source.Width / 2, source.Height / 2, 2),
                targetChroma + offsetY / 2 * targetWidth + offsetX,
                targetWidth,
                drawWidth / 2,
                drawHeight / 2,
                rotation,
                mirror,
                chromaLevels);
        }
    }

    /// <summary>Copies a plane, optionally flipping it vertically and/or reversing each row.</summary>
    /// <param name="pairs">The interleaved UV plane: reversing a row keeps each U,V pair in order.</param>
    private static unsafe void CopyPlane(byte* source, byte* target, int rowBytes, int rows, bool pairs, bool flipRows, bool reverseRows, Levels? levels)
    {
        for (int row = 0; row < rows; row++)
        {
            byte* from = source + (flipRows ? rows - 1 - row : row) * rowBytes;
            byte* to = target + row * rowBytes;
            if (reverseRows) ReverseRow(from, to, rowBytes, pairs, levels);
            else if (levels is null) Buffer.MemoryCopy(from, to, rowBytes, rowBytes);
            else levels.Convert(from, to, rowBytes);
        }
    }

    private static unsafe void ReverseRow(byte* from, byte* to, int length, bool pairs, Levels? levels)
    {
        int i = 0;
        for (; i + 16 <= length; i += 16)
        {
            var block = Vector128.Load(from + length - 16 - i);
            block = pairs
                ? Vector128.Shuffle(block.AsUInt16(), Vector128.Create((ushort)7, 6, 5, 4, 3, 2, 1, 0)).AsByte()
                : Vector128.Shuffle(block, Vector128.Create((byte)15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 0));
            if (levels is not null) block = levels.Convert(block);
            block.Store(to + i);
        }
        int sample = pairs ? 2 : 1;
        var table = levels?.Table ?? Levels.Identity;
        for (; i < length; i += sample)
        {
            for (int k = 0; k < sample; k++) to[i + k] = table[from[length - sample - i + k]];
        }
    }

    /// <summary>Bilinear resampling of one plane into a <paramref name="drawWidth"/>x<paramref name="drawHeight"/> area.</summary>
    private static unsafe void Resample(
        byte* source,
        Plane plane,
        byte* target,
        int targetStride,
        int drawWidth,
        int drawHeight,
        int rotation,
        bool mirror,
        Levels? levels)
    {
        // With a quarter turn the output columns walk the source rows and the output rows walk the source columns.
        bool swapped = rotation is 90 or 270;
        int rotatedWidth = swapped ? plane.Height : plane.Width;
        int rotatedHeight = swapped ? plane.Width : plane.Height;
        var columns = Coordinates(drawWidth, rotatedWidth, (rotation is 90 or 180) ^ mirror);
        var rows = Coordinates(drawHeight, rotatedHeight, rotation is 180 or 270);
        fixed (byte* table = levels?.Table ?? Levels.Identity)
        {
            if (swapped) ResampleSwapped(source, plane, target, targetStride, columns, rows, table);
            else ResampleUpright(source, plane, target, targetStride, columns, rows, table);
        }
    }

    /// <summary>
    /// No quarter turn: each output row blends its two source rows with SIMD (16-bit, no rounding yet), then
    /// each output pixel blends two of those values. Same math as one 4-tap blend, so the result is identical.
    /// </summary>
    private static unsafe void ResampleUpright(byte* source, Plane plane, byte* target, int targetStride, int[] columns, int[] rows, byte* levels)
    {
        int step = plane.Step;
        int stride = plane.Width * step;
        var taps = Taps.Build(columns, plane.Width - 1, step);
        var blended = ArrayPool<ushort>.Shared.Rent(stride);
        try
        {
            fixed (ushort* line = blended)
            fixed (int* near = taps.Near, far = taps.Far, weights = taps.Weights)
            {
                for (int row = 0; row < rows.Length; row++)
                {
                    int y0 = rows[row] >> 8;
                    int y1 = Math.Min(y0 + 1, plane.Height - 1);
                    BlendRows(source + y0 * stride, source + y1 * stride, line, stride, rows[row] & (FixedOne - 1));
                    byte* output = target + row * targetStride;
                    if (step == 1)
                    {
                        for (int column = 0; column < columns.Length; column++)
                        {
                            int weight = weights[column];
                            output[column] = levels[(line[near[column]] * (FixedOne - weight) + line[far[column]] * weight + (1 << 15)) >> 16];
                        }
                    }
                    else
                    {
                        for (int column = 0; column < columns.Length; column++)
                        {
                            int weight = weights[column];
                            ushort* a = line + near[column];
                            ushort* b = line + far[column];
                            output[column * 2] = levels[(a[0] * (FixedOne - weight) + b[0] * weight + (1 << 15)) >> 16];
                            output[column * 2 + 1] = levels[(a[1] * (FixedOne - weight) + b[1] * weight + (1 << 15)) >> 16];
                        }
                    }
                }
            }
        }
        finally
        {
            ArrayPool<ushort>.Shared.Return(blended);
        }
    }

    /// <summary>top * (1 - weight) + bottom * weight in 8.8 fixed point; at most 255 * 256, so it fits 16 bits.</summary>
    private static unsafe void BlendRows(byte* top, byte* bottom, ushort* output, int length, int weight)
    {
        var upper = Vector128.Create((ushort)(FixedOne - weight));
        var lower = Vector128.Create((ushort)weight);
        int i = 0;
        for (; i + 16 <= length; i += 16)
        {
            var (top0, top1) = Vector128.Widen(Vector128.Load(top + i));
            var (bottom0, bottom1) = Vector128.Widen(Vector128.Load(bottom + i));
            (top0 * upper + bottom0 * lower).Store(output + i);
            (top1 * upper + bottom1 * lower).Store(output + i + 8);
        }
        for (; i < length; i++) output[i] = (ushort)(top[i] * (FixedOne - weight) + bottom[i] * weight);
    }

    /// <summary>Quarter turn: plain 4-tap blend per pixel (the source is read down its columns).</summary>
    private static unsafe void ResampleSwapped(byte* source, Plane plane, byte* target, int targetStride, int[] columns, int[] rows, byte* levels)
    {
        int step = plane.Step;
        int stride = plane.Width * step;
        var taps = Taps.Build(columns, plane.Height - 1, stride);
        fixed (int* near = taps.Near, far = taps.Far, weights = taps.Weights)
        {
            for (int row = 0; row < rows.Length; row++)
            {
                int x0 = rows[row] >> 8;
                int fx = rows[row] & (FixedOne - 1);
                byte* left = source + x0 * step;
                byte* right = source + Math.Min(x0 + 1, plane.Width - 1) * step;
                byte* output = target + row * targetStride;
                for (int column = 0; column < columns.Length; column++)
                {
                    int fy = weights[column];
                    int top = near[column];
                    int bottom = far[column];
                    for (int channel = 0; channel < step; channel++)
                    {
                        int upper = left[top + channel] * (FixedOne - fx) + right[top + channel] * fx;
                        int lower = left[bottom + channel] * (FixedOne - fx) + right[bottom + channel] * fx;
                        output[column * step + channel] = levels[(upper * (FixedOne - fy) + lower * fy + (1 << 15)) >> 16];
                    }
                }
            }
        }
    }

    /// <summary>Maps each of <paramref name="count"/> output pixels to the center of its source span (8.8 fixed point).</summary>
    private static int[] Coordinates(int count, int sourceLength, bool reversed)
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

    /// <summary>A source plane; <see cref="Step"/> is 2 for the interleaved UV plane.</summary>
    private readonly record struct Plane(int Width, int Height, int Step);

    /// <summary>Per output position: offsets of the two source samples to blend and the weight of the second.</summary>
    private sealed record Taps(int[] Near, int[] Far, int[] Weights)
    {
        public static Taps Build(int[] coordinates, int maxIndex, int scale)
        {
            var near = new int[coordinates.Length];
            var far = new int[coordinates.Length];
            var weights = new int[coordinates.Length];
            for (int i = 0; i < coordinates.Length; i++)
            {
                int index = coordinates[i] >> 8;
                near[i] = index * scale;
                far[i] = Math.Min(index + 1, maxIndex) * scale;
                weights[i] = coordinates[i] & (FixedOne - 1);
            }
            return new Taps(near, far, weights);
        }
    }

    /// <summary>
    /// Full-range (JPEG) to video-range conversion: 16 + round(y * 219 / 255) for luma and
    /// 128 + round((c - 128) * 224 / 255) for chroma, rewritten as floor((value * factor + offset) / 255) so it
    /// runs in 16-bit SIMD lanes. The table holds the same values for the scalar code.
    /// </summary>
    private sealed class Levels
    {
        public static readonly byte[] Identity = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();

        public static readonly Levels Luma = new(219, 4207);

        public static readonly Levels Chroma = new(224, 4095);

        private readonly ushort factor;
        private readonly ushort offset;

        private Levels(ushort factor, ushort offset)
        {
            this.factor = factor;
            this.offset = offset;
            Table = Enumerable.Range(0, 256).Select(value => (byte)DivideBy255(value * factor + offset)).ToArray();
        }

        public byte[] Table { get; }

        public Vector128<byte> Convert(Vector128<byte> values)
        {
            var (lower, upper) = Vector128.Widen(values);
            return Vector128.Narrow(Scale(lower), Scale(upper));
        }

        public unsafe void Convert(byte* from, byte* to, int length)
        {
            int i = 0;
            for (; i + 16 <= length; i += 16) Convert(Vector128.Load(from + i)).Store(to + i);
            for (; i < length; i++) to[i] = Table[from[i]];
        }

        private Vector128<ushort> Scale(Vector128<ushort> values) =>
            DivideBy255(values * Vector128.Create(factor) + Vector128.Create(offset));

        // floor(x / 255) for the values used here (at most 255 * 224 + 4095); the tests check every input.
        private static Vector128<ushort> DivideBy255(Vector128<ushort> x) => (x + Vector128<ushort>.One + (x >> 8)) >> 8;

        private static int DivideBy255(int x) => (x + 1 + (x >> 8)) >> 8;
    }
}
