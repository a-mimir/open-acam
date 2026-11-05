using System.Diagnostics;
using System.Runtime.InteropServices;
using DirectN;
using DirectN.Extensions;
using DirectN.Extensions.Com;
using OpenAcam.Core.Protocol;
using OpenAcam.Core.Video;

namespace OpenAcam.Media.Windows;

/// <summary>
/// Decodes H.264 with the Microsoft H.264 decoder MFT in low-latency mode, producing NV12.
/// </summary>
/// <remarks>
/// When the GPU has a video decoder the MFT runs on it (DXVA through a Direct3D 11 device) and the frame is
/// copied back to memory; this takes most of the CPU work away (software decoding costs about 10 ms per
/// 1080p frame). Without one, or if the GPU fails mid-stream, it decodes in software.
/// </remarks>
public sealed class MediaFoundationH264Decoder : IVideoDecoder
{
    private const long HundredNanosecondsPerMicrosecond = 10;

    private readonly int width;
    private readonly int height;
    private readonly int fps;
    private readonly int visibleWidth;
    private readonly int visibleHeight;
    private IComObject<IMFTransform> transform = null!;
    private GpuDevice? gpu;
    private OutputFormat output;

    /// <param name="preferHardware">Try the GPU first; false always decodes in software.</param>
    public MediaFoundationH264Decoder(int width, int height, int fps, bool preferHardware = true)
    {
        ComRuntime.EnsureMediaFoundationStarted();
        this.width = width;
        this.height = height;
        this.fps = fps;
        visibleWidth = width & ~1;
        visibleHeight = height & ~1;
        if (preferHardware)
        {
            try
            {
                Start(hardware: true);
                return;
            }
            catch (Exception e)
            {
                Trace.TraceWarning($"Hardware H.264 decoding is not available, decoding in software: {e.Message}");
            }
        }
        Start(hardware: false);
    }

    /// <summary>True while frames are decoded on the GPU.</summary>
    public bool IsHardware => gpu is not null;

    public Nv12Frame? Decode(EncodedVideoFrame frame)
    {
        try
        {
            return DecodeFrame(frame);
        }
        catch (Exception e) when (gpu is not null)
        {
            // A GPU reset or driver update loses the device. The caller skips to the next keyframe, which
            // carries SPS/PPS, so a fresh software decoder picks the stream up from there.
            Trace.TraceWarning($"Hardware H.264 decoding failed, switching to software: {e.Message}");
            Stop();
            Start(hardware: false);
            throw;
        }
    }

    public void Dispose() => Stop();

    private void Start(bool hardware)
    {
        transform = ComObject<IMFTransform>.CoCreate(Constants.CLSID_CMSH264DecoderMFT)
            ?? throw new InvalidOperationException("The Microsoft H.264 decoder is not available");
        try
        {
            using (var attributes = transform.GetAttributes())
            {
                // Without low-latency mode the decoder buffers several frames before returning the first one.
                attributes?.Set(Constants.CODECAPI_AVLowLatencyMode, 1u);
                if (hardware)
                {
                    if (attributes is null || attributes.Object.GetUINT32(Constants.MF_SA_D3D11_AWARE, out var aware).IsError || aware == 0)
                    {
                        throw new NotSupportedException("The H.264 decoder does not support Direct3D 11");
                    }
                    // The device manager must be set before the media types.
                    gpu = GpuDevice.Create();
                    gpu.AttachTo(transform.Object);
                }
            }
            SetInputType();
            output = SetOutputType();
            transform.Object.ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0).ThrowOnError();
            transform.Object.ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0).ThrowOnError();
        }
        catch
        {
            Stop();
            throw;
        }
    }

    private void Stop()
    {
        transform.Object.ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_END_STREAMING, 0);
        transform.Dispose();
        gpu?.Dispose();
        gpu = null;
    }

    private Nv12Frame? DecodeFrame(EncodedVideoFrame frame)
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

    private void SetInputType()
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
                // FromPointer takes ownership of the reference the decoder handed over. GPU samples come from a
                // small pool, so it goes back as soon as the frame is copied.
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

    /// <summary>
    /// Copies the visible area out of the decoder's (padded, possibly strided) NV12 buffer. A GPU buffer is read
    /// back by Media Foundation when it is locked.
    /// </summary>
    private unsafe Nv12Frame CopyFrame(IMFSample sample)
    {
        sample.GetSampleTime(out var time);
        sample.ConvertToContiguousBuffer(out var contiguous).ThrowOnError();
        using var buffer = new ComObject<IMFMediaBuffer>(contiguous);

        int frameWidth = Math.Min(visibleWidth, output.CodedWidth) & ~1;
        int frameHeight = Math.Min(visibleHeight, output.CodedHeight) & ~1;
        var frame = Nv12Frame.Rent(frameWidth, frameHeight, time / HundredNanosecondsPerMicrosecond, output.FullRange);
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
        int frameWidth = frame.Width;
        var y = frame.Y;
        var uv = frame.UV;
        byte* chroma = source + pitch * output.CodedHeight;
        for (int row = 0; row < frame.Height; row++)
        {
            new ReadOnlySpan<byte>(source + row * pitch, frameWidth).CopyTo(y.Slice(row * frameWidth, frameWidth));
        }
        for (int row = 0; row < frame.Height / 2; row++)
        {
            new ReadOnlySpan<byte>(chroma + row * pitch, frameWidth).CopyTo(uv.Slice(row * frameWidth, frameWidth));
        }
    }

    private readonly record struct OutputFormat(
        int CodedWidth,
        int CodedHeight,
        int Stride,
        bool FullRange,
        uint BufferSize,
        bool ProvidesSamples);

    /// <summary>A Direct3D 11 device with video support, handed to the decoder through a DXGI device manager.</summary>
    private sealed class GpuDevice : IDisposable
    {
        private readonly IComObject<ID3D11Device> device;
        private readonly IComObject<IMFDXGIDeviceManager> manager;

        private GpuDevice(IComObject<ID3D11Device> device, IComObject<IMFDXGIDeviceManager> manager)
        {
            this.device = device;
            this.manager = manager;
        }

        public static GpuDevice Create()
        {
            var device = D3D11Functions.D3D11CreateDevice(null!, D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE, D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_VIDEO_SUPPORT)
                ?? throw new NotSupportedException("No Direct3D 11 device with video support");
            try
            {
                // The decoder's worker threads and the readback share the device's immediate context.
                if (device.Object is ID3D10Multithread multithread) multithread.SetMultithreadProtected(true);
                Functions.MFCreateDXGIDeviceManager(out var token, out var created).ThrowOnError();
                var manager = new ComObject<IMFDXGIDeviceManager>(created);
                nint pointer = ComObject.ToComInstanceOfType<ID3D11Device>(device.Object);
                try
                {
                    manager.Object.ResetDevice(pointer, token).ThrowOnError();
                }
                catch
                {
                    manager.Dispose();
                    throw;
                }
                finally
                {
                    Marshal.Release(pointer);
                }
                return new GpuDevice(device, manager);
            }
            catch
            {
                device.Dispose();
                throw;
            }
        }

        public void AttachTo(IMFTransform transform)
        {
            nint pointer = ComObject.ToComInstanceOfType<IMFDXGIDeviceManager>(manager.Object);
            try
            {
                transform.ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_SET_D3D_MANAGER, (nuint)pointer).ThrowOnError();
            }
            finally
            {
                Marshal.Release(pointer);
            }
        }

        public void Dispose()
        {
            manager.Dispose();
            device.Dispose();
        }
    }
}
