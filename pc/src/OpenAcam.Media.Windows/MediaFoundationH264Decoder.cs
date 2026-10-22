using System.Runtime.InteropServices;
using DirectN;
using DirectN.Extensions;
using DirectN.Extensions.Com;
using OpenAcam.Core.Protocol;
using OpenAcam.Core.Video;

namespace OpenAcam.Media.Windows;

/// <summary>
/// Decodes H.264 with the Microsoft H.264 decoder MFT in low-latency mode, producing NV12.
/// Runs in software (no Direct3D manager), which is fast enough for 1080p30 and 720p60.
/// </summary>
public sealed class MediaFoundationH264Decoder : IVideoDecoder
{
    private const long HundredNanosecondsPerMicrosecond = 10;

    private readonly IComObject<IMFTransform> transform;
    private readonly int visibleWidth;
    private readonly int visibleHeight;
    private OutputFormat output;

    public MediaFoundationH264Decoder(int width, int height, int fps)
    {
        ComRuntime.EnsureMediaFoundationStarted();
        visibleWidth = width & ~1;
        visibleHeight = height & ~1;
        transform = ComObject<IMFTransform>.CoCreate(Constants.CLSID_CMSH264DecoderMFT)
            ?? throw new InvalidOperationException("The Microsoft H.264 decoder is not available");
        try
        {
            // Without low-latency mode the decoder buffers several frames before returning the first one.
            using (var attributes = transform.GetAttributes())
            {
                attributes?.Set(Constants.CODECAPI_AVLowLatencyMode, 1u);
            }
            SetInputType(width, height, fps);
            output = SetOutputType();
            transform.Object.ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0).ThrowOnError();
            transform.Object.ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0).ThrowOnError();
        }
        catch
        {
            transform.Dispose();
            throw;
        }
    }

    public Nv12Frame? Decode(EncodedVideoFrame frame)
    {
        using var input = CreateInputSample(frame);
        var hr = transform.Object.ProcessInput(0, input.Object, 0);
        Nv12Frame? decoded = null;
        if (hr == Constants.MF_E_NOTACCEPTING)
        {
            // The decoder holds output we have not collected yet; drain it, then feed the frame again.
            decoded = Drain(decoded);
            hr = transform.Object.ProcessInput(0, input.Object, 0);
        }
        hr.ThrowOnError();
        return Drain(decoded);
    }

    public void Dispose()
    {
        transform.Object.ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_END_STREAMING, 0);
        transform.Dispose();
    }

    private void SetInputType(int width, int height, int fps)
    {
        Functions.MFCreateMediaType(out var created).ThrowOnError();
        using var type = new ComObject<IMFMediaType>(created);
        type.Object.SetGUID(Constants.MF_MT_MAJOR_TYPE, Constants.MFMediaType_Video).ThrowOnError();
        type.Object.SetGUID(Constants.MF_MT_SUBTYPE, Constants.MFVideoFormat_H264).ThrowOnError();
        type.Object.SetSize(Constants.MF_MT_FRAME_SIZE, (uint)width, (uint)height);
        type.Object.SetRatio(Constants.MF_MT_FRAME_RATE, (uint)Math.Max(fps, 1), 1);
        type.Object.SetUINT32(Constants.MF_MT_INTERLACE_MODE, (uint)MFVideoInterlaceMode.MFVideoInterlace_Progressive).ThrowOnError();
        transform.Object.SetInputType(0, type.Object, 0).ThrowOnError();
    }

    /// <summary>Picks NV12 among the output types and reads its layout. Called again on stream changes.</summary>
    private OutputFormat SetOutputType()
    {
        for (uint index = 0; ; index++)
        {
            var hr = transform.Object.GetOutputAvailableType(0, index, out var candidate);
            if (hr.IsError) throw new InvalidOperationException($"The H.264 decoder offers no NV12 output ({hr})");
            using var type = new ComObject<IMFMediaType>(candidate);
            if (type.Object.GetGUID(Constants.MF_MT_SUBTYPE, out var subtype).IsError || subtype != Constants.MFVideoFormat_NV12) continue;

            transform.Object.SetOutputType(0, type.Object, 0).ThrowOnError();
            type.Object.TryGetSize(Constants.MF_MT_FRAME_SIZE, out var codedWidth, out var codedHeight);
            var stride = type.Object.GetUInt32(Constants.MF_MT_DEFAULT_STRIDE, codedWidth);
            var fullRange = type.Object.GetUInt32(Constants.MF_MT_VIDEO_NOMINAL_RANGE) == (uint)MFNominalRange.MFNominalRange_0_255;
            transform.Object.GetOutputStreamInfo(0, out var info).ThrowOnError();
            var providesSamples = (info.dwFlags & (uint)_MFT_OUTPUT_STREAM_INFO_FLAGS.MFT_OUTPUT_STREAM_PROVIDES_SAMPLES) != 0;
            return new OutputFormat((int)codedWidth, (int)codedHeight, (int)stride, fullRange, info.cbSize, providesSamples);
        }
    }

    private static unsafe IComObject<IMFSample> CreateInputSample(EncodedVideoFrame frame)
    {
        Functions.MFCreateMemoryBuffer((uint)frame.Data.Length, out var createdBuffer).ThrowOnError();
        using var buffer = new ComObject<IMFMediaBuffer>(createdBuffer);
        buffer.Object.Lock(out var pointer, 0, 0).ThrowOnError();
        try
        {
            frame.Data.Span.CopyTo(new Span<byte>((void*)pointer, frame.Data.Length));
        }
        finally
        {
            buffer.Object.Unlock();
        }
        buffer.Object.SetCurrentLength((uint)frame.Data.Length).ThrowOnError();

        Functions.MFCreateSample(out var createdSample).ThrowOnError();
        var sample = new ComObject<IMFSample>(createdSample);
        sample.Object.AddBuffer(buffer.Object).ThrowOnError();
        sample.Object.SetSampleTime(frame.PtsUs * HundredNanosecondsPerMicrosecond).ThrowOnError();
        return sample;
    }

    /// <summary>Collects every frame the decoder has ready and returns the newest (older ones are released).</summary>
    private Nv12Frame? Drain(Nv12Frame? newest)
    {
        while (true)
        {
            using var provided = output.ProvidesSamples ? null : CreateOutputSample(output.BufferSize);
            var buffers = new MFT_OUTPUT_DATA_BUFFER[1];
            nint ourSample = provided is null ? 0 : ComObject.ToComInstanceOfType<IMFSample>(provided.Object);
            buffers[0].pSample = ourSample;
            HRESULT hr;
            try
            {
                hr = transform.Object.ProcessOutput(0, 1, buffers, out _);
            }
            finally
            {
                if (ourSample != 0) Marshal.Release(ourSample);
                if (buffers[0].pEvents != 0) Marshal.Release(buffers[0].pEvents);
            }

            if (hr == Constants.MF_E_TRANSFORM_NEED_MORE_INPUT) return newest;
            if (hr == Constants.MF_E_TRANSFORM_STREAM_CHANGE)
            {
                output = SetOutputType();
                continue;
            }
            hr.ThrowOnError();

            Nv12Frame frame;
            if (provided is not null)
            {
                frame = CopyFrame(provided.Object);
            }
            else
            {
                // FromPointer takes ownership of the reference the decoder handed over.
                using var fromDecoder = ComObject.FromPointer<IMFSample>(buffers[0].pSample)
                    ?? throw new InvalidOperationException("The decoder returned no sample");
                frame = CopyFrame(fromDecoder.Object);
            }
            newest?.Dispose();
            newest = frame;
        }
    }

    private static IComObject<IMFSample> CreateOutputSample(uint size)
    {
        Functions.MFCreateMemoryBuffer(size, out var createdBuffer).ThrowOnError();
        using var buffer = new ComObject<IMFMediaBuffer>(createdBuffer);
        Functions.MFCreateSample(out var createdSample).ThrowOnError();
        var sample = new ComObject<IMFSample>(createdSample);
        sample.Object.AddBuffer(buffer.Object).ThrowOnError();
        return sample;
    }

    /// <summary>Copies the visible area out of the decoder's (padded, possibly strided) NV12 buffer.</summary>
    private unsafe Nv12Frame CopyFrame(IMFSample sample)
    {
        sample.GetSampleTime(out var time);
        sample.ConvertToContiguousBuffer(out var contiguous).ThrowOnError();
        using var buffer = new ComObject<IMFMediaBuffer>(contiguous);

        int width = Math.Min(visibleWidth, output.CodedWidth) & ~1;
        int height = Math.Min(visibleHeight, output.CodedHeight) & ~1;
        var frame = Nv12Frame.Rent(width, height, time / HundredNanosecondsPerMicrosecond, output.FullRange);
        try
        {
            if (buffer.Object is IMF2DBuffer buffer2D && buffer2D.Lock2D(out var scanline0, out var pitch).IsSuccess)
            {
                try
                {
                    CopyPlanes((byte*)scanline0, pitch, frame);
                }
                finally
                {
                    buffer2D.Unlock2D();
                }
            }
            else
            {
                buffer.Object.Lock(out var data, 0, 0).ThrowOnError();
                try
                {
                    CopyPlanes((byte*)data, output.Stride, frame);
                }
                finally
                {
                    buffer.Object.Unlock();
                }
            }
            return frame;
        }
        catch
        {
            frame.Dispose();
            throw;
        }
    }

    private unsafe void CopyPlanes(byte* source, int pitch, Nv12Frame frame)
    {
        int width = frame.Width;
        var y = frame.Y;
        var uv = frame.UV;
        byte* chroma = source + pitch * output.CodedHeight;
        for (int row = 0; row < frame.Height; row++)
        {
            new ReadOnlySpan<byte>(source + row * pitch, width).CopyTo(y.Slice(row * width, width));
        }
        for (int row = 0; row < frame.Height / 2; row++)
        {
            new ReadOnlySpan<byte>(chroma + row * pitch, width).CopyTo(uv.Slice(row * width, width));
        }
    }

    private readonly record struct OutputFormat(
        int CodedWidth,
        int CodedHeight,
        int Stride,
        bool FullRange,
        uint BufferSize,
        bool ProvidesSamples);
}
