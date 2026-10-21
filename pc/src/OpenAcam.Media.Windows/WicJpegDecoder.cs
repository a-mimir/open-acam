using DirectN;
using DirectN.Extensions;
using DirectN.Extensions.Com;
using OpenAcam.Core.Protocol;
using OpenAcam.Core.Video;

namespace OpenAcam.Media.Windows;

/// <summary>
/// Decodes MJPEG frames with WIC. JPEG stores YCbCr, so the planar path copies Y and CbCr straight into
/// an NV12 frame with no color conversion; other JPEGs go through BGRA.
/// </summary>
public sealed class WicJpegDecoder : IVideoDecoder
{
    private static readonly Guid[] PlaneFormats = [Constants.GUID_WICPixelFormat8bppY, Constants.GUID_WICPixelFormat16bppCbCr];

    private readonly IComObject<IWICImagingFactory> factory;
    private readonly WICBitmapPlaneDescription[] planeDescriptions = new WICBitmapPlaneDescription[2];
    private readonly WICBitmapPlane[] planes = new WICBitmapPlane[2];

    public WicJpegDecoder()
    {
        ComRuntime.EnsureComInitialized();
        factory = ComObject<IWICImagingFactory>.CoCreate(Constants.CLSID_WICImagingFactory)
            ?? throw new InvalidOperationException("WIC is not available");
    }

    public unsafe Nv12Frame? Decode(EncodedVideoFrame frame)
    {
        fixed (byte* data = frame.Data.Span)
        {
            factory.Object.CreateStream(out var wicStream).ThrowOnError();
            using var stream = new ComObject<IWICStream>(wicStream);
            stream.Object.InitializeFromMemory((nint)data, (uint)frame.Data.Length).ThrowOnError();
            using var decoder = factory.CreateDecoderFromStream(stream.Object, null, WICDecodeOptions.WICDecodeMetadataCacheOnDemand);
            decoder.Object.GetFrame(0, out var bitmapFrame).ThrowOnError();
            using var source = new ComObject<IWICBitmapFrameDecode>(bitmapFrame);
            source.Object.GetSize(out var width, out var height).ThrowOnError();

            var result = Nv12Frame.Rent((int)width & ~1, (int)height & ~1, frame.PtsUs, fullRange: true);
            try
            {
                if (!TryCopyPlanar(source.Object, result)) CopyThroughBgra(source.Object, result);
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }
    }

    public void Dispose() => factory.Dispose();

    private unsafe bool TryCopyPlanar(IWICBitmapFrameDecode source, Nv12Frame target)
    {
        if (source is not IWICPlanarBitmapSourceTransform planar) return false;
        uint width = (uint)target.Width;
        uint height = (uint)target.Height;
        var hr = planar.DoesSupportTransform(
            ref width,
            ref height,
            WICBitmapTransformOptions.WICBitmapTransformRotate0,
            WICPlanarOptions.WICPlanarOptionsDefault,
            PlaneFormats,
            planeDescriptions,
            (uint)PlaneFormats.Length,
            out var supported);
        if (hr.IsError || !supported || width != target.Width || height != target.Height) return false;

        fixed (byte* buffer = target.Data)
        {
            uint lumaSize = width * height;
            planes[0] = new WICBitmapPlane { Format = PlaneFormats[0], pbBuffer = (nint)buffer, cbStride = width, cbBufferSize = lumaSize };
            planes[1] = new WICBitmapPlane { Format = PlaneFormats[1], pbBuffer = (nint)(buffer + lumaSize), cbStride = width, cbBufferSize = lumaSize / 2 };
            var rect = new WICRect { X = 0, Y = 0, Width = (int)width, Height = (int)height };
            planar.CopyPixels(
                rect,
                width,
                height,
                WICBitmapTransformOptions.WICBitmapTransformRotate0,
                WICPlanarOptions.WICPlanarOptionsDefault,
                planes,
                (uint)planes.Length).ThrowOnError();
        }
        return true;
    }

    private unsafe void CopyThroughBgra(IWICBitmapFrameDecode source, Nv12Frame target)
    {
        using var converter = factory.CreateFormatConverter();
        converter.Object.Initialize(
            source,
            Constants.GUID_WICPixelFormat32bppBGRA,
            WICBitmapDitherType.WICBitmapDitherTypeNone,
            null!,
            0,
            WICBitmapPaletteType.WICBitmapPaletteTypeCustom).ThrowOnError();

        int stride = target.Width * 4;
        var bgra = new byte[stride * target.Height];
        var rect = new WICRect { X = 0, Y = 0, Width = target.Width, Height = target.Height };
        fixed (byte* pixels = bgra)
        {
            converter.Object.CopyPixels((nint)(&rect), (uint)stride, (uint)bgra.Length, (nint)pixels).ThrowOnError();
        }
        Nv12Converter.FromBgra(bgra, stride, target);
    }
}
