// Event and state handling adapted from VCamNetSample by Simon Mourier (MIT): https://github.com/smourier/VCamNetSample
namespace OpenAcam.VirtualCamera;

/// <summary>
/// The camera's only stream. Offers the NV12 formats of <see cref="VirtualCameraChannel.Formats"/>. Frame Server
/// requests samples far faster than any camera produces them, so RequestSample only queues the request; a
/// delivery thread answers it when the next frame arrives from the OpenACam app (lowest latency, paced by the
/// phone), repeating the last frame or showing the placeholder at a low rate when nothing arrives.
/// </summary>
[GeneratedComClass]
public partial class MediaStream : IMFAttributes, IMFMediaStream2, IMFMediaStream, IMFMediaEventGenerator, IKsControl, IDisposable
{
    private const uint AllocatorSamples = 10;
    private const long HundredNanosecondsPerSecond = 10_000_000;
    private const int IdleIntervalMs = 100;
    private const int AllocatorRetryMs = 5;

    private readonly Lock gate = new();
    private readonly MediaSource source;
    private readonly FrameReceiver receiver = new();
    private readonly Queue<nint> pendingTokens = new();
    private readonly SemaphoreSlim pendingRequests = new(0);
    private Thread? deliveryThread;
    private volatile bool delivering;
    private IComObject<IMFMediaEventQueue>? queue;
    private IComObject<IMFStreamDescriptor>? descriptor;
    private IComObject<IMFVideoSampleAllocatorEx>? allocator;
    private MF_STREAM_STATE state;
    private VideoFormat format = VirtualCameraChannel.Formats[0];
    private byte[] placeholder = [];
    private long samplesDelivered;

    public MediaStream(MediaSource source, uint index)
    {
        this.source = source;
        Attributes = new MFAttributes(nameof(MediaStream));
        Attributes.Set(Constants.MF_DEVICESTREAM_STREAM_CATEGORY, Constants.PINNAME_VIDEO_CAPTURE);
        Attributes.Set(Constants.MF_DEVICESTREAM_STREAM_ID, index);
        Attributes.Set(Constants.MF_DEVICESTREAM_FRAMESERVER_SHARED, 1u);
        Attributes.Set(Constants.MF_DEVICESTREAM_ATTRIBUTE_FRAMESOURCE_TYPES, (uint)MFFrameSourceTypes.MFFrameSourceTypes_Color);

        Functions.MFCreateEventQueue(out var createdQueue).ThrowOnError();
        queue = new ComObject<IMFMediaEventQueue>(createdQueue);

        var types = VirtualCameraChannel.Formats.Select(CreateNv12Type).ToArray();
        try
        {
            var rawTypes = types.Select(t => t.Object).ToArray();
            Functions.MFCreateStreamDescriptor(index, (uint)rawTypes.Length, rawTypes, out var createdDescriptor).ThrowOnError();
            createdDescriptor.GetMediaTypeHandler(out var createdHandler).ThrowOnError();
            using var handler = new ComObject<IMFMediaTypeHandler>(createdHandler);
            handler.Object.SetCurrentMediaType(rawTypes[0]).ThrowOnError();
            descriptor = new ComObject<IMFStreamDescriptor>(createdDescriptor);
        }
        finally
        {
            foreach (var type in types) type.Dispose();
        }
    }

    internal MFAttributes Attributes { get; }

    private static ComObject<IMFMediaType> CreateNv12Type(VideoFormat videoFormat)
    {
        Functions.MFCreateMediaType(out var created).ThrowOnError();
        var type = new ComObject<IMFMediaType>(created);
        type.Set(Constants.MF_MT_MAJOR_TYPE, Constants.MFMediaType_Video);
        type.Set(Constants.MF_MT_SUBTYPE, Constants.MFVideoFormat_NV12);
        type.SetSize(Constants.MF_MT_FRAME_SIZE, (uint)videoFormat.Width, (uint)videoFormat.Height);
        type.Set(Constants.MF_MT_DEFAULT_STRIDE, (uint)videoFormat.Width);
        type.Set(Constants.MF_MT_INTERLACE_MODE, (uint)MFVideoInterlaceMode.MFVideoInterlace_Progressive);
        type.Set(Constants.MF_MT_ALL_SAMPLES_INDEPENDENT, 1u);
        type.SetRatio(Constants.MF_MT_FRAME_RATE, (uint)videoFormat.Fps, 1);
        type.SetRatio(Constants.MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
        type.Set(Constants.MF_MT_AVG_BITRATE, (uint)(videoFormat.Width * videoFormat.Height * 12 * videoFormat.Fps));
        type.Set(Constants.MF_MT_VIDEO_NOMINAL_RANGE, (uint)MFNominalRange.MFNominalRange_16_235);
        type.Set(Constants.MF_MT_YUV_MATRIX, (uint)MFVideoTransferMatrix.MFVideoTransferMatrix_BT601);
        return type;
    }

    public HRESULT Start(IMFMediaType? type)
    {
        lock (gate)
        {
            if (queue is null || allocator is null) return Constants.MF_E_SHUTDOWN;
            if (type is not null)
            {
                allocator.Object.InitializeSampleAllocator(AllocatorSamples, type).ThrowOnError();
                format = ReadFormat(type);
                placeholder = Placeholder.Create(format.Width, format.Height);
            }
            receiver.Start(format);
            if (!delivering)
            {
                delivering = true;
                deliveryThread = new Thread(DeliveryLoop) { IsBackground = true, Name = "OpenAcamSampleDelivery" };
                deliveryThread.Start();
            }
            queue.Object.QueueEventParamVar((uint)MF_EVENT_TYPE.MEStreamStarted, Guid.Empty, Constants.S_OK, 0).ThrowOnError();
            state = MF_STREAM_STATE.MF_STREAM_STATE_RUNNING;
            Log.Write($"Stream started {format.Width}x{format.Height} @ {format.Fps} fps");
            return Constants.S_OK;
        }
    }

    public HRESULT Stop()
    {
        StopDelivery();
        lock (gate)
        {
            if (queue is null || allocator is null) return Constants.MF_E_SHUTDOWN;
            receiver.Stop();
            allocator.Object.UninitializeSampleAllocator();
            queue.Object.QueueEventParamVar((uint)MF_EVENT_TYPE.MEStreamStopped, Guid.Empty, Constants.S_OK, 0).ThrowOnError();
            state = MF_STREAM_STATE.MF_STREAM_STATE_STOPPED;
            Log.Write($"Stream stopped after {samplesDelivered} samples");
            return Constants.S_OK;
        }
    }

    internal void Shutdown()
    {
        StopDelivery();
        receiver.Stop();
        lock (gate) queue?.Object.Shutdown();
    }

    private void StopDelivery()
    {
        if (!delivering) return;
        delivering = false;
        pendingRequests.Release();
        deliveryThread?.Join(TimeSpan.FromSeconds(2));
        deliveryThread = null;
        lock (gate)
        {
            while (pendingTokens.TryDequeue(out var token))
            {
                if (token != 0) Marshal.Release(token);
            }
        }
    }

    internal HRESULT SetAllocator(nint allocatorPointer)
    {
        if (allocatorPointer == 0) return Constants.E_POINTER;
        // The caller keeps its reference: the wrapper takes its own (no UniqueInstance, which would steal it).
        allocator = DirectN.Extensions.Com.ComObject.FromPointer<IMFVideoSampleAllocatorEx>(allocatorPointer, CreateObjectFlags.None);
        return allocator is null ? Constants.E_NOINTERFACE : Constants.S_OK;
    }

    public HRESULT RequestSample(nint token)
    {
        lock (gate)
        {
            if (queue is null || allocator is null || !delivering) return Constants.MF_E_SHUTDOWN;
            // The token identifies the request; keep it alive until its sample is delivered.
            if (token != 0) Marshal.AddRef(token);
            pendingTokens.Enqueue(token);
        }
        pendingRequests.Release();
        return Constants.S_OK;
    }

    private void DeliveryLoop()
    {
        Functions.CoInitializeEx(0, (uint)COINIT.COINIT_MULTITHREADED);
        while (true)
        {
            pendingRequests.Wait();
            if (!delivering) return;
            int frameIntervalMs = 1000 / Math.Max(1, format.Fps);
            receiver.WaitForFrame(receiver.IsReceiving ? Math.Clamp(frameIntervalMs * 2, 20, 200) : IdleIntervalMs);
            if (!delivering) return;

            nint token;
            lock (gate)
            {
                if (!pendingTokens.TryDequeue(out token)) continue;
            }
            try
            {
                Deliver(token);
            }
            catch (Exception e)
            {
                Log.Write($"Sample delivery failed: {e}");
            }
            finally
            {
                if (token != 0) Marshal.Release(token);
            }
        }
    }

    private void Deliver(nint token)
    {
        // When every sample is still in use downstream, wait a little for one to come back.
        while (delivering && !TryDeliver(token)) Thread.Sleep(AllocatorRetryMs);
    }

    /// <summary>Returns false when the allocator has no free sample.</summary>
    private bool TryDeliver(nint token)
    {
        lock (gate)
        {
            if (queue is null || allocator is null) return true;
            var hr = allocator.Object.AllocateSample(out var created);
            if (hr == Constants.MF_E_SAMPLEALLOCATOR_EMPTY) return false;
            hr.ThrowOnError();

            using var sample = new ComObject<IMFSample>(created);
            sample.Object.SetSampleTime(Functions.MFGetSystemTime()).ThrowOnError();
            sample.Object.SetSampleDuration(HundredNanosecondsPerSecond / format.Fps).ThrowOnError();
            Fill(sample.Object);
            if (token != 0) sample.Object.SetUnknown(Constants.MFSampleExtension_Token, token).ThrowOnError();
            DirectN.Extensions.Com.ComObject.WithComInstance(sample, unknown =>
            {
                queue.Object.QueueEventParamUnk((uint)MF_EVENT_TYPE.MEMediaSample, Guid.Empty, Constants.S_OK, unknown).ThrowOnError();
            });

            // Samples go back to the allocator only once their wrappers are collected (same workaround as
            // VCamNetSample); cheap at camera frame rates.
            if (++samplesDelivered % (AllocatorSamples / 2) == 0) GC.Collect();
            return true;
        }
    }

    private unsafe void Fill(IMFSample sample)
    {
        sample.GetBufferByIndex(0, out var createdBuffer).ThrowOnError();
        using var buffer = new ComObject<IMFMediaBuffer>(createdBuffer);
        if (buffer.Object is IMF2DBuffer buffer2D)
        {
            buffer2D.Lock2D(out var scanline0, out var pitch).ThrowOnError();
            try
            {
                Write((byte*)scanline0, pitch);
            }
            finally
            {
                buffer2D.Unlock2D();
            }
            buffer2D.GetContiguousLength(out var length).ThrowOnError();
            buffer.Object.SetCurrentLength(length).ThrowOnError();
        }
        else
        {
            buffer.Object.Lock(out var data, 0, 0).ThrowOnError();
            try
            {
                Write((byte*)data, format.Width);
            }
            finally
            {
                buffer.Object.Unlock();
            }
            buffer.Object.SetCurrentLength((uint)VirtualCameraChannel.Nv12Size(format.Width, format.Height)).ThrowOnError();
        }
    }

    /// <summary>Writes NV12 rows at <paramref name="pitch"/> bytes per row; the UV plane follows the Y plane.</summary>
    private unsafe void Write(byte* destination, int pitch)
    {
        if (receiver.TryCopyLatest(format, destination, pitch)) return;
        fixed (byte* source = placeholder)
        {
            Nv12Copy.Rows(source, format.Width, destination, pitch, format.Width, format.Height);
        }
    }

    private static VideoFormat ReadFormat(IMFMediaType type)
    {
        type.TryGetSize(Constants.MF_MT_FRAME_SIZE, out var width, out var height);
        type.TryGetRatio(Constants.MF_MT_FRAME_RATE, out var numerator, out var denominator);
        var fps = denominator == 0 ? 30 : (int)Math.Max(1, numerator / denominator);
        return new VideoFormat((int)width, (int)height, fps);
    }

    public HRESULT GetStreamState(out MF_STREAM_STATE value)
    {
        value = state;
        return Constants.S_OK;
    }

    public HRESULT SetStreamState(MF_STREAM_STATE value)
    {
        if (state == value) return Constants.S_OK;
        switch (value)
        {
            case MF_STREAM_STATE.MF_STREAM_STATE_STOPPED:
                return Stop();
            case MF_STREAM_STATE.MF_STREAM_STATE_PAUSED:
                if (state != MF_STREAM_STATE.MF_STREAM_STATE_RUNNING) return Constants.MF_E_INVALID_STATE_TRANSITION;
                state = value;
                return Constants.S_OK;
            case MF_STREAM_STATE.MF_STREAM_STATE_RUNNING:
                return Start(null);
            default:
                return Constants.MF_E_INVALID_STATE_TRANSITION;
        }
    }

    public HRESULT GetMediaSource(out IMFMediaSource mediaSource)
    {
        mediaSource = source;
        return Constants.S_OK;
    }

    public HRESULT GetStreamDescriptor(out IMFStreamDescriptor streamDescriptor)
    {
        lock (gate)
        {
            if (descriptor is null)
            {
                streamDescriptor = null!;
                return Constants.MF_E_SHUTDOWN;
            }
            streamDescriptor = descriptor.Object;
            return Constants.S_OK;
        }
    }

    public HRESULT BeginGetEvent(IMFAsyncCallback callback, nint stateObject)
    {
        lock (gate)
        {
            return queue?.Object.BeginGetEvent(callback, stateObject) ?? Constants.MF_E_SHUTDOWN;
        }
    }

    public HRESULT EndGetEvent(IMFAsyncResult result, out IMFMediaEvent evt)
    {
        lock (gate)
        {
            if (queue is null)
            {
                evt = null!;
                return Constants.MF_E_SHUTDOWN;
            }
            return queue.Object.EndGetEvent(result, out evt);
        }
    }

    public HRESULT GetEvent(MEDIA_EVENT_GENERATOR_GET_EVENT_FLAGS flags, out IMFMediaEvent evt)
    {
        lock (gate)
        {
            if (queue is null)
            {
                evt = null!;
                return Constants.MF_E_SHUTDOWN;
            }
            return queue.Object.GetEvent((uint)flags, out evt);
        }
    }

    public HRESULT QueueEvent(uint type, in Guid extendedType, HRESULT hrStatus, nint value)
    {
        lock (gate)
        {
            return queue?.Object.QueueEventParamVar(type, extendedType, hrStatus, value) ?? Constants.MF_E_SHUTDOWN;
        }
    }

    public HRESULT KsEvent(in KSIDENTIFIER Event, uint EventLength, nint EventData, uint DataLength, out uint BytesReturned)
    {
        BytesReturned = 0;
        return HRESULT.FromWin32(WIN32_ERROR.ERROR_SET_NOT_FOUND);
    }

    public HRESULT KsMethod(in KSIDENTIFIER Method, uint MethodLength, nint MethodData, uint DataLength, out uint BytesReturned)
    {
        BytesReturned = 0;
        return HRESULT.FromWin32(WIN32_ERROR.ERROR_SET_NOT_FOUND);
    }

    public HRESULT KsProperty(in KSIDENTIFIER Property, uint PropertyLength, nint PropertyData, uint DataLength, out uint BytesReturned)
    {
        BytesReturned = 0;
        return HRESULT.FromWin32(WIN32_ERROR.ERROR_SET_NOT_FOUND);
    }

    public void Dispose()
    {
        receiver.Dispose();
        Attributes.Dispose();
        Interlocked.Exchange(ref descriptor, null)?.Dispose();
        Interlocked.Exchange(ref queue, null)?.Dispose();
        Interlocked.Exchange(ref allocator, null)?.Dispose();
        GC.SuppressFinalize(this);
    }

    HRESULT IMFAttributes.Compare(IMFAttributes? pTheirs, MF_ATTRIBUTES_MATCH_TYPE MatchType, out BOOL pbResult) => ((IMFAttributes)Attributes).Compare(pTheirs, MatchType, out pbResult);
    HRESULT IMFAttributes.CompareItem(in Guid guidKey, in PROPVARIANT Value, out BOOL pbResult) => ((IMFAttributes)Attributes).CompareItem(guidKey, Value, out pbResult);
    HRESULT IMFAttributes.CopyAllItems(IMFAttributes? pDest) => ((IMFAttributes)Attributes).CopyAllItems(pDest);
    HRESULT IMFAttributes.DeleteAllItems() => ((IMFAttributes)Attributes).DeleteAllItems();
    HRESULT IMFAttributes.DeleteItem(in Guid guidKey) => ((IMFAttributes)Attributes).DeleteItem(guidKey);
    HRESULT IMFAttributes.GetAllocatedBlob(in Guid guidKey, out nint ppBuf, out uint pcbSize) => ((IMFAttributes)Attributes).GetAllocatedBlob(guidKey, out ppBuf, out pcbSize);
    HRESULT IMFAttributes.GetAllocatedString(in Guid guidKey, out PWSTR ppwszValue, out uint pcchLength) => ((IMFAttributes)Attributes).GetAllocatedString(guidKey, out ppwszValue, out pcchLength);
    HRESULT IMFAttributes.GetBlob(in Guid guidKey, nint pBuf, uint cbBufSize, nint pcbBlobSize) => ((IMFAttributes)Attributes).GetBlob(guidKey, pBuf, cbBufSize, pcbBlobSize);
    HRESULT IMFAttributes.GetBlobSize(in Guid guidKey, out uint pcbBlobSize) => ((IMFAttributes)Attributes).GetBlobSize(guidKey, out pcbBlobSize);
    HRESULT IMFAttributes.GetCount(out uint pcItems) => ((IMFAttributes)Attributes).GetCount(out pcItems);
    HRESULT IMFAttributes.GetDouble(in Guid guidKey, out double pfValue) => ((IMFAttributes)Attributes).GetDouble(guidKey, out pfValue);
    HRESULT IMFAttributes.GetGUID(in Guid guidKey, out Guid pguidValue) => ((IMFAttributes)Attributes).GetGUID(guidKey, out pguidValue);
    HRESULT IMFAttributes.GetItem(in Guid guidKey, nint pValue) => ((IMFAttributes)Attributes).GetItem(guidKey, pValue);
    HRESULT IMFAttributes.GetItemByIndex(uint unIndex, out Guid pguidKey, nint pValue) => ((IMFAttributes)Attributes).GetItemByIndex(unIndex, out pguidKey, pValue);
    HRESULT IMFAttributes.GetItemType(in Guid guidKey, out MF_ATTRIBUTE_TYPE pType) => ((IMFAttributes)Attributes).GetItemType(guidKey, out pType);
    HRESULT IMFAttributes.GetString(in Guid guidKey, PWSTR pwszValue, uint cchBufSize, nint pcchLength) => ((IMFAttributes)Attributes).GetString(guidKey, pwszValue, cchBufSize, pcchLength);
    HRESULT IMFAttributes.GetStringLength(in Guid guidKey, out uint pcchLength) => ((IMFAttributes)Attributes).GetStringLength(guidKey, out pcchLength);
    HRESULT IMFAttributes.GetUINT32(in Guid guidKey, out uint punValue) => ((IMFAttributes)Attributes).GetUINT32(guidKey, out punValue);
    HRESULT IMFAttributes.GetUINT64(in Guid guidKey, out ulong punValue) => ((IMFAttributes)Attributes).GetUINT64(guidKey, out punValue);
    HRESULT IMFAttributes.GetUnknown(in Guid guidKey, in Guid riid, out nint ppv) => ((IMFAttributes)Attributes).GetUnknown(guidKey, riid, out ppv);
    HRESULT IMFAttributes.LockStore() => ((IMFAttributes)Attributes).LockStore();
    HRESULT IMFAttributes.SetBlob(in Guid guidKey, nint pBuf, uint cbBufSize) => ((IMFAttributes)Attributes).SetBlob(guidKey, pBuf, cbBufSize);
    HRESULT IMFAttributes.SetDouble(in Guid guidKey, double fValue) => ((IMFAttributes)Attributes).SetDouble(guidKey, fValue);
    HRESULT IMFAttributes.SetGUID(in Guid guidKey, in Guid guidValue) => ((IMFAttributes)Attributes).SetGUID(guidKey, guidValue);
    HRESULT IMFAttributes.SetItem(in Guid guidKey, in PROPVARIANT Value) => ((IMFAttributes)Attributes).SetItem(guidKey, Value);
    HRESULT IMFAttributes.SetString(in Guid guidKey, PWSTR wszValue) => ((IMFAttributes)Attributes).SetString(guidKey, wszValue);
    HRESULT IMFAttributes.SetUINT32(in Guid guidKey, uint unValue) => ((IMFAttributes)Attributes).SetUINT32(guidKey, unValue);
    HRESULT IMFAttributes.SetUINT64(in Guid guidKey, ulong unValue) => ((IMFAttributes)Attributes).SetUINT64(guidKey, unValue);
    HRESULT IMFAttributes.SetUnknown(in Guid guidKey, nint pUnknown) => ((IMFAttributes)Attributes).SetUnknown(guidKey, pUnknown);
    HRESULT IMFAttributes.UnlockStore() => ((IMFAttributes)Attributes).UnlockStore();
}
