using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace OpenAcam.Core.Video;

/// <summary>
/// NV12 ↔ BGRA conversion with BT.601 coefficients (what phone cameras produce).
/// </summary>
/// <remarks>
/// Runs on the calling thread on purpose: spreading one frame over the thread pool cost about ten times more
/// CPU in spinning workers than the conversion itself. AVX2 handles 8 pixels per step with the same integer
/// math as the scalar code, so both give identical results.
/// </remarks>
public static class Nv12Converter
{
    /// <summary>Writes opaque BGRA pixels into <paramref name="destination"/> (<paramref name="stride"/> bytes per row).</summary>
    public static unsafe void ToBgra(Nv12Frame frame, Span<byte> destination, int stride)
    {
        int width = frame.Width;
        int height = frame.Height;
        if (stride < width * 4 || destination.Length < stride * height) throw new ArgumentException("Destination is too small for the frame");
        var coefficients = Coefficients.For(frame.FullRange);
        fixed (byte* source = frame.Data)
        fixed (byte* target = destination)
        {
            byte* y = source;
            byte* uv = source + width * height;
            for (int row = 0; row < height; row++)
            {
                ConvertRow(y + row * width, uv + row / 2 * width, (uint*)(target + row * stride), width, coefficients);
            }
        }
    }

    /// <summary>
    /// Writes a half-size image (<paramref name="stride"/> bytes per row): each output pixel averages 2x2 source
    /// pixels and uses their chroma sample.
    /// Used for previews shown at half the frame size or less: a quarter of the work and of the GPU upload.
    /// </summary>
    public static unsafe void ToBgraHalf(Nv12Frame frame, Span<byte> destination, int stride)
    {
        int width = frame.Width / 2;
        int height = frame.Height / 2;
        if (stride < width * 4 || destination.Length < stride * height) throw new ArgumentException("Destination is too small for the frame");
        var coefficients = Coefficients.For(frame.FullRange);
        fixed (byte* source = frame.Data)
        fixed (byte* target = destination)
        {
            byte* y = source;
            byte* uv = source + frame.Width * frame.Height;
            for (int row = 0; row < height; row++)
            {
                byte* top = y + row * 2 * frame.Width;
                ConvertHalfRow(top, top + frame.Width, uv + row * frame.Width, (uint*)(target + row * stride), width, coefficients);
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

    /// <summary>Fixed-point (8 fraction bits) YCbCr → RGB factors for one range.</summary>
    private readonly record struct Coefficients(int LumaOffset, int LumaScale, int RedV, int GreenU, int GreenV, int BlueU)
    {
        private static readonly Coefficients Full = new(0, 256, 359, -88, -183, 454);
        private static readonly Coefficients Video = new(16, 298, 409, -100, -208, 516);

        public static Coefficients For(bool fullRange) => fullRange ? Full : Video;
    }

    private static unsafe void ConvertRow(byte* y, byte* uv, uint* output, int width, Coefficients c)
    {
        int col = 0;
        if (Avx2.IsSupported)
        {
            var even = Vector256.Create(0, 0, 2, 2, 4, 4, 6, 6);
            var odd = Vector256.Create(1, 1, 3, 3, 5, 5, 7, 7);
            for (; col + 8 <= width; col += 8)
            {
                var luma = Avx2.ConvertToVector256Int32(y + col);
                // Pixels col..col+7 share the 4 chroma pairs starting at byte col.
                var chroma = Avx2.ConvertToVector256Int32(uv + col);
                var u = Avx2.PermuteVar8x32(chroma, even);
                var v = Avx2.PermuteVar8x32(chroma, odd);
                Avx.Store(output + col, ToBgra(luma, u, v, c).AsUInt32());
            }
        }
        for (; col < width; col++)
        {
            output[col] = ToBgra(y[col], uv[col & ~1], uv[(col & ~1) + 1], c);
        }
    }

    private static unsafe void ConvertHalfRow(byte* top, byte* bottom, byte* uv, uint* output, int width, Coefficients c)
    {
        int col = 0;
        if (Avx2.IsSupported)
        {
            var lowByte = Vector128.Create((ushort)0x00FF);
            var one = Vector128.Create((ushort)1);
            for (; col + 8 <= width; col += 8)
            {
                // 16 source columns of two rows → 8 averaged pixels.
                var vertical = Sse2.Average(Sse2.LoadVector128(top + col * 2), Sse2.LoadVector128(bottom + col * 2)).AsUInt16();
                var averaged = ((vertical & lowByte) + (vertical >> 8) + one) >> 1;
                var luma = Avx2.ConvertToVector256Int32(averaged);
                // Output pixel col uses chroma pair col: 8 pairs, 16 bytes.
                var pairs = Sse2.LoadVector128(uv + col * 2).AsUInt16();
                var u = Avx2.ConvertToVector256Int32(pairs & lowByte);
                var v = Avx2.ConvertToVector256Int32(pairs >> 8);
                Avx.Store(output + col, ToBgra(luma, u, v, c).AsUInt32());
            }
        }
        for (; col < width; col++)
        {
            // Same rounding as the SIMD path: rows first, then columns.
            int left = (top[col * 2] + bottom[col * 2] + 1) >> 1;
            int right = (top[col * 2 + 1] + bottom[col * 2 + 1] + 1) >> 1;
            output[col] = ToBgra((left + right + 1) >> 1, uv[col * 2], uv[col * 2 + 1], c);
        }
    }

    private static Vector256<int> ToBgra(Vector256<int> y, Vector256<int> cb, Vector256<int> cr, Coefficients c)
    {
        var u = cb - Vector256.Create(128);
        var v = cr - Vector256.Create(128);
        var luma = (y - Vector256.Create(c.LumaOffset)) * Vector256.Create(c.LumaScale) + Vector256.Create(128);
        var r = Channel((luma + v * Vector256.Create(c.RedV)) >> 8);
        var g = Channel((luma + u * Vector256.Create(c.GreenU) + v * Vector256.Create(c.GreenV)) >> 8);
        var b = Channel((luma + u * Vector256.Create(c.BlueU)) >> 8);
        return b | (g << 8) | (r << 16) | Vector256.Create(unchecked((int)0xFF000000));
    }

    private static Vector256<int> Channel(Vector256<int> value) => Vector256.Min(Vector256.Max(value, Vector256<int>.Zero), Vector256.Create(255));

    private static uint ToBgra(int y, int cb, int cr, Coefficients c)
    {
        int u = cb - 128;
        int v = cr - 128;
        int luma = (y - c.LumaOffset) * c.LumaScale + 128;
        uint r = Clamp((luma + c.RedV * v) >> 8);
        uint g = Clamp((luma + c.GreenU * u + c.GreenV * v) >> 8);
        uint b = Clamp((luma + c.BlueU * u) >> 8);
        return b | g << 8 | r << 16 | 0xFF000000u;
    }

    private static byte Clamp(int value) => (byte)Math.Clamp(value, 0, 255);
}
