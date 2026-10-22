using System.Diagnostics;
using System.Runtime.InteropServices;
using DirectN;
using DirectN.Extensions;
using DirectN.Extensions.Com;
using OpenAcam.Core.Video;
using OpenAcam.Shared;

namespace OpenAcam.Media.Windows.VirtualCamera;

/// <summary>
/// Opens the "OpenACam" camera through Media Foundation exactly like a camera app does, to test the whole
/// virtual camera path (registration, Frame Server, media source, pipe) without a third-party app.
/// </summary>
public sealed class VirtualCameraReader : IDisposable
{
    private const uint FirstVideoStream = 0xFFFFFFFC; // MF_SOURCE_READER_FIRST_VIDEO_STREAM

    private readonly IComObject<IMFMediaSource> source;
    private readonly IComObject<IMFSourceReader> reader;

    private VirtualCameraReader(IComObject<IMFMediaSource> source, IComObject<IMFSourceReader> reader, int width, int height)
    {
        this.source = source;
        this.reader = reader;
        Width = width;
        Height = height;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Names of every video capture device Media Foundation sees.</summary>
    public static IReadOnlyList<string> ListCameraNames()
    {
        using var query = CreateVideoDeviceQuery();
        var names = new List<string>();
        foreach (var device in query.EnumDeviceSources())
        {
            using (device) names.Add(device.Object.GetString(Constants.MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME) ?? "?");
        }
        return names;
    }

    /// <summary>Opens the camera in NV12 at the given size and frame rate, or returns null if no such camera exists.</summary>
    public static VirtualCameraReader? Open(int width, int height, int fps)
    {
        using var query = CreateVideoDeviceQuery();
        foreach (var device in query.EnumDeviceSources())
        {
            using (device)
            {
                // Windows lists it as "OpenACam (Windows Virtual Camera)".
                var name = device.Object.GetString(Constants.MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME);
                if (name is null || !name.StartsWith(VirtualCameraChannel.FriendlyName, StringComparison.Ordinal)) continue;

                // FromPointer takes ownership of the reference ActivateObject returned.
                device.Object.ActivateObject(typeof(IMFMediaSource).GUID, out var pointer).ThrowOnError();
                var mediaSource = ComObject.FromPointer<IMFMediaSource>(pointer)!;
                Functions.MFCreateSourceReaderFromMediaSource(mediaSource.Object, null!, out var createdReader).ThrowOnError();
                var sourceReader = new ComObject<IMFSourceReader>(createdReader);

                Functions.MFCreateMediaType(out var createdType).ThrowOnError();
                using var type = new ComObject<IMFMediaType>(createdType);
                type.Object.SetGUID(Constants.MF_MT_MAJOR_TYPE, Constants.MFMediaType_Video).ThrowOnError();
                type.Object.SetGUID(Constants.MF_MT_SUBTYPE, Constants.MFVideoFormat_NV12).ThrowOnError();
                type.Object.SetSize(Constants.MF_MT_FRAME_SIZE, (uint)width, (uint)height);
                type.Object.SetRatio(Constants.MF_MT_FRAME_RATE, (uint)fps, 1);
                sourceReader.Object.SetCurrentMediaType(FirstVideoStream, 0, type.Object).ThrowOnError();
                return new VirtualCameraReader(mediaSource, sourceReader, width, height);
            }
        }
        return null;
    }

    private static ComObject<IMFAttributes> CreateVideoDeviceQuery()
    {
        ComRuntime.EnsureMediaFoundationStarted();
        Functions.MFCreateAttributes(out var created, 1).ThrowOnError();
        var query = new ComObject<IMFAttributes>(created);
        query.Object.SetGUID(Constants.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE, Constants.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID).ThrowOnError();
        return query;
    }

    /// <summary>Blocks until the next frame arrives and returns it, or null on a stream gap.</summary>
    public unsafe Nv12Frame? ReadFrame()
    {
        uint actualStream, flags;
        long timestamp;
        nint samplePointer;
        reader.Object.ReadSample(FirstVideoStream, 0, (nint)(&actualStream), (nint)(&flags), (nint)(&timestamp), (nint)(&samplePointer)).ThrowOnError();
        LastFlags = flags;
        if (samplePointer == 0) return null;

        using var sample = ComObject.FromPointer<IMFSample>(samplePointer)!;
        sample.Object.ConvertToContiguousBuffer(out var createdBuffer).ThrowOnError();
        using var buffer = new ComObject<IMFMediaBuffer>(createdBuffer);
        uint maxLength, currentLength;
        buffer.Object.Lock(out var data, (nint)(&maxLength), (nint)(&currentLength)).ThrowOnError();
        try
        {
            var frame = Nv12Frame.Rent(Width, Height, timestamp / 10, fullRange: false);
            LastSampleLength = (int)currentLength;
            var copied = Math.Min(frame.Length, (int)currentLength);
            new ReadOnlySpan<byte>((void*)data, copied).CopyTo(frame.Data);
            return frame;
        }
        finally
        {
            buffer.Object.Unlock();
        }
    }

    /// <summary>Byte length of the last sample, to spot size mismatches.</summary>
    public int LastSampleLength { get; private set; }

    /// <summary>MF_SOURCE_READER_FLAG values of the last read (1 = error, 2 = end of stream, 0x100 = stream tick).</summary>
    public uint LastFlags { get; private set; }

    public void Dispose()
    {
        reader.Dispose();
        try
        {
            source.Object.Shutdown();
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Media source shutdown failed: {e.Message}");
        }
        source.Dispose();
    }
}
