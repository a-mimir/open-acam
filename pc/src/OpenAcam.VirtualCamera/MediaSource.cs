// Adapted from VCamNetSample by Simon Mourier (MIT): https://github.com/smourier/VCamNetSample
namespace OpenAcam.VirtualCamera;

/// <summary>The virtual camera device as Frame Server sees it: one video stream, live, NV12.</summary>
[GeneratedComClass]
public partial class MediaSource :
    IMFAttributes,
    IMFMediaSourceEx,
    IMFMediaSource,
    IMFMediaEventGenerator,
    IMFSampleAllocatorControl,
    IMFGetService,
    IKsControl,
    IDisposable
{
    private readonly Lock gate = new();
    private readonly MFAttributes attributes = new(nameof(MediaSource));
    private readonly MediaStream[] streams;
    private ComObject<IMFMediaEventQueue>? queue;
    private ComObject<IMFPresentationDescriptor>? presentationDescriptor;

    public MediaSource()
    {
        streams = [new MediaStream(this, 0)];

        // Profiles let camera apps tell normal (up to 30 fps) and high frame rate (60 fps) modes apart.
        const uint streamId = 0;
        Functions.MFCreateSensorProfile(Constants.KSCAMERAPROFILE_Legacy, 0, PWSTR.Null, out var legacy).ThrowOnError();
        legacy.AddProfileFilter(streamId, PWSTR.From("((RES==;FRT<=30,1;SUT==))")).ThrowOnError();
        Functions.MFCreateSensorProfile(Constants.KSCAMERAPROFILE_HighFrameRate, 0, PWSTR.Null, out var high).ThrowOnError();
        high.AddProfileFilter(streamId, PWSTR.From("((RES==;FRT>=60,1;SUT==))")).ThrowOnError();
        Functions.MFCreateSensorProfileCollection(out var created).ThrowOnError();
        using var collection = new ComObject<IMFSensorProfileCollection>(created);
        collection.Object.AddProfile(legacy).ThrowOnError();
        collection.Object.AddProfile(high).ThrowOnError();
        attributes.Set(Constants.MF_DEVICEMFT_SENSORPROFILE_COLLECTION, collection);

        presentationDescriptor = CreatePresentationDescriptor(streams);

        Functions.MFCreateEventQueue(out var eventQueue).ThrowOnError();
        queue = new ComObject<IMFMediaEventQueue>(eventQueue);
    }

    private static unsafe ComObject<IMFPresentationDescriptor> CreatePresentationDescriptor(MediaStream[] streams)
    {
        // A native array of IMFStreamDescriptor pointers, on the stack so it cannot move during the call.
        var pointers = stackalloc nint[streams.Length];
        try
        {
            for (var i = 0; i < streams.Length; i++)
            {
                streams[i].GetStreamDescriptor(out var descriptor).ThrowOnError();
                pointers[i] = DirectN.Extensions.Com.ComObject.ToComInstanceOfType<IMFStreamDescriptor>(descriptor);
            }
            Functions.MFCreatePresentationDescriptor((uint)streams.Length, (nint)pointers, out var presentation).ThrowOnError();
            return new ComObject<IMFPresentationDescriptor>(presentation);
        }
        finally
        {
            for (var i = 0; i < streams.Length; i++)
            {
                if (pointers[i] != 0) Marshal.Release(pointers[i]);
            }
        }
    }

    private int GetStreamIndexById(uint id)
    {
        for (var i = 0; i < streams.Length; i++)
        {
            if (streams[i].GetStreamDescriptor(out var descriptor).IsError) return -1;
            if (descriptor.GetStreamIdentifier(out var streamId).IsError) return -1;
            if (streamId == id) return i;
        }
        return -1;
    }

    public HRESULT BeginGetEvent(IMFAsyncCallback callback, nint state)
    {
        lock (gate)
        {
            return queue?.Object.BeginGetEvent(callback, state) ?? Constants.MF_E_SHUTDOWN;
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

    public HRESULT CreatePresentationDescriptor(out IMFPresentationDescriptor descriptor)
    {
        lock (gate)
        {
            if (presentationDescriptor is null)
            {
                descriptor = null!;
                return Constants.MF_E_SHUTDOWN;
            }
            return presentationDescriptor.Object.Clone(out descriptor);
        }
    }

    public HRESULT GetAllocatorUsage(uint outputStreamID, out uint inputStreamID, out MFSampleAllocatorUsage usage)
    {
        lock (gate)
        {
            inputStreamID = outputStreamID;
            usage = 0;
            if (outputStreamID >= streams.Length || GetStreamIndexById(outputStreamID) < 0) return Constants.E_FAIL;
            usage = MFSampleAllocatorUsage.MFSampleAllocatorUsage_UsesProvidedAllocator;
            return Constants.S_OK;
        }
    }

    public HRESULT SetDefaultAllocator(uint outputStreamID, nint allocator)
    {
        lock (gate)
        {
            var index = outputStreamID < streams.Length ? GetStreamIndexById(outputStreamID) : -1;
            return index < 0 ? Constants.E_FAIL : streams[index].SetAllocator(allocator);
        }
    }

    public HRESULT GetCharacteristics(out uint characteristics)
    {
        characteristics = (uint)MFMEDIASOURCE_CHARACTERISTICS.MFMEDIASOURCE_IS_LIVE;
        return Constants.S_OK;
    }

    public HRESULT GetSourceAttributes(out IMFAttributes sourceAttributes)
    {
        sourceAttributes = attributes;
        return Constants.S_OK;
    }

    public HRESULT GetStreamAttributes(uint streamIdentifier, out IMFAttributes streamAttributes)
    {
        lock (gate)
        {
            var index = streamIdentifier < streams.Length ? GetStreamIndexById(streamIdentifier) : -1;
            if (index < 0)
            {
                streamAttributes = null!;
                return Constants.E_FAIL;
            }
            streamAttributes = streams[index].Attributes;
            return Constants.S_OK;
        }
    }

    /// <summary>Frames are always copied from system memory, so the Direct3D manager is not needed.</summary>
    public HRESULT SetD3DManager(nint manager) => Constants.S_OK;

    public HRESULT Pause() => Constants.MF_E_INVALID_STATE_TRANSITION;

    public unsafe HRESULT Start(IMFPresentationDescriptor? descriptor, nint guidTimeFormat, nint startPosition)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(descriptor);
            if (guidTimeFormat != 0 && *(Guid*)guidTimeFormat != Guid.Empty) return Constants.E_INVALIDARG;

            lock (gate)
            {
                if (queue is null || presentationDescriptor is null) return Constants.MF_E_SHUTDOWN;

                descriptor.GetStreamDescriptorCount(out var count).ThrowOnError();
                if (count != streams.Length) return Constants.E_INVALIDARG;

                var time = Functions.MFGetSystemTime();
                for (var i = 0; i < count; i++)
                {
                    descriptor.GetStreamDescriptorByIndex((uint)i, out var selected, out var requested).ThrowOnError();
                    var requestedDescriptor = new ComObject<IMFStreamDescriptor>(requested, false);
                    requestedDescriptor.Object.GetStreamIdentifier(out var id).ThrowOnError();
                    var index = GetStreamIndexById(id);
                    if (index < 0) return Constants.E_INVALIDARG;

                    presentationDescriptor.Object.GetStreamDescriptorByIndex((uint)index, out var thisSelected, out _).ThrowOnError();
                    streams[i].GetStreamState(out var state).ThrowOnError();
                    if (thisSelected && state == MF_STREAM_STATE.MF_STREAM_STATE_STOPPED) thisSelected = false;
                    else if (!thisSelected && state != MF_STREAM_STATE.MF_STREAM_STATE_STOPPED) thisSelected = true;
                    if (selected == thisSelected) continue;

                    if (selected)
                    {
                        presentationDescriptor.Object.SelectStream((uint)index).ThrowOnError();
                        DirectN.Extensions.Com.ComObject.WithComInstanceOfType<IMFMediaStream>(streams[index], unknown =>
                        {
                            queue.Object.QueueEventParamUnk((uint)MF_EVENT_TYPE.MENewStream, Guid.Empty, Constants.S_OK, unknown).ThrowOnError();
                        }, createIfNeeded: true);

                        requestedDescriptor.Object.GetMediaTypeHandler(out var createdHandler).ThrowOnError();
                        using var handler = new ComObject<IMFMediaTypeHandler>(createdHandler);
                        handler.Object.GetCurrentMediaType(out var createdType).ThrowOnError();
                        using var type = new ComObject<IMFMediaType>(createdType);
                        streams[index].Start(type.Object).ThrowOnError();
                    }
                    else
                    {
                        presentationDescriptor.Object.DeselectStream((uint)index).ThrowOnError();
                        streams[index].Stop().ThrowOnError();
                    }
                }

                using var timeValue = new PropVariant(time);
                var detached = timeValue.Detached;
                queue.Object.QueueEventParamVar((uint)MF_EVENT_TYPE.MESourceStarted, Guid.Empty, Constants.S_OK, (nint)(&detached)).ThrowOnError();
                return Constants.S_OK;
            }
        }
        catch (Exception e)
        {
            Log.Write($"MediaSource.Start failed: {e}");
            return e.HResult;
        }
    }

    public unsafe HRESULT Stop()
    {
        try
        {
            lock (gate)
            {
                if (queue is null || presentationDescriptor is null) return Constants.MF_E_SHUTDOWN;
                var time = Functions.MFGetSystemTime();
                for (var i = 0; i < streams.Length; i++)
                {
                    streams[i].Stop().ThrowOnError();
                    presentationDescriptor.Object.DeselectStream((uint)i).ThrowOnError();
                }
                using var timeValue = new PropVariant(time);
                var detached = timeValue.Detached;
                queue.Object.QueueEventParamVar((uint)MF_EVENT_TYPE.MESourceStopped, Guid.Empty, Constants.S_OK, (nint)(&detached)).ThrowOnError();
                return Constants.S_OK;
            }
        }
        catch (Exception e)
        {
            Log.Write($"MediaSource.Stop failed: {e}");
            return e.HResult;
        }
    }

    public HRESULT Shutdown()
    {
        lock (gate)
        {
            if (queue is null) return Constants.MF_E_SHUTDOWN;
            foreach (var stream in streams) stream.Shutdown();
            queue.Object.Shutdown();
            attributes.NativeObject.DeleteAllItems();
            return Constants.S_OK;
        }
    }

    public HRESULT GetService(in Guid guidService, in Guid riid, out nint ppvObject)
    {
        ppvObject = 0;
        return Constants.E_NOINTERFACE;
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
        foreach (var stream in streams) stream.Dispose();
        attributes.Dispose();
        Interlocked.Exchange(ref queue, null)?.Dispose();
        Interlocked.Exchange(ref presentationDescriptor, null)?.Dispose();
        GC.SuppressFinalize(this);
    }

    HRESULT IMFAttributes.Compare(IMFAttributes? pTheirs, MF_ATTRIBUTES_MATCH_TYPE MatchType, out BOOL pbResult) => ((IMFAttributes)attributes).Compare(pTheirs, MatchType, out pbResult);
    HRESULT IMFAttributes.CompareItem(in Guid guidKey, in PROPVARIANT Value, out BOOL pbResult) => ((IMFAttributes)attributes).CompareItem(guidKey, Value, out pbResult);
    HRESULT IMFAttributes.CopyAllItems(IMFAttributes? pDest) => ((IMFAttributes)attributes).CopyAllItems(pDest);
    HRESULT IMFAttributes.DeleteAllItems() => ((IMFAttributes)attributes).DeleteAllItems();
    HRESULT IMFAttributes.DeleteItem(in Guid guidKey) => ((IMFAttributes)attributes).DeleteItem(guidKey);
    HRESULT IMFAttributes.GetAllocatedBlob(in Guid guidKey, out nint ppBuf, out uint pcbSize) => ((IMFAttributes)attributes).GetAllocatedBlob(guidKey, out ppBuf, out pcbSize);
    HRESULT IMFAttributes.GetAllocatedString(in Guid guidKey, out PWSTR ppwszValue, out uint pcchLength) => ((IMFAttributes)attributes).GetAllocatedString(guidKey, out ppwszValue, out pcchLength);
    HRESULT IMFAttributes.GetBlob(in Guid guidKey, nint pBuf, uint cbBufSize, nint pcbBlobSize) => ((IMFAttributes)attributes).GetBlob(guidKey, pBuf, cbBufSize, pcbBlobSize);
    HRESULT IMFAttributes.GetBlobSize(in Guid guidKey, out uint pcbBlobSize) => ((IMFAttributes)attributes).GetBlobSize(guidKey, out pcbBlobSize);
    HRESULT IMFAttributes.GetCount(out uint pcItems) => ((IMFAttributes)attributes).GetCount(out pcItems);
    HRESULT IMFAttributes.GetDouble(in Guid guidKey, out double pfValue) => ((IMFAttributes)attributes).GetDouble(guidKey, out pfValue);
    HRESULT IMFAttributes.GetGUID(in Guid guidKey, out Guid pguidValue) => ((IMFAttributes)attributes).GetGUID(guidKey, out pguidValue);
    HRESULT IMFAttributes.GetItem(in Guid guidKey, nint pValue) => ((IMFAttributes)attributes).GetItem(guidKey, pValue);
    HRESULT IMFAttributes.GetItemByIndex(uint unIndex, out Guid pguidKey, nint pValue) => ((IMFAttributes)attributes).GetItemByIndex(unIndex, out pguidKey, pValue);
    HRESULT IMFAttributes.GetItemType(in Guid guidKey, out MF_ATTRIBUTE_TYPE pType) => ((IMFAttributes)attributes).GetItemType(guidKey, out pType);
    HRESULT IMFAttributes.GetString(in Guid guidKey, PWSTR pwszValue, uint cchBufSize, nint pcchLength) => ((IMFAttributes)attributes).GetString(guidKey, pwszValue, cchBufSize, pcchLength);
    HRESULT IMFAttributes.GetStringLength(in Guid guidKey, out uint pcchLength) => ((IMFAttributes)attributes).GetStringLength(guidKey, out pcchLength);
    HRESULT IMFAttributes.GetUINT32(in Guid guidKey, out uint punValue) => ((IMFAttributes)attributes).GetUINT32(guidKey, out punValue);
    HRESULT IMFAttributes.GetUINT64(in Guid guidKey, out ulong punValue) => ((IMFAttributes)attributes).GetUINT64(guidKey, out punValue);
    HRESULT IMFAttributes.GetUnknown(in Guid guidKey, in Guid riid, out nint ppv) => ((IMFAttributes)attributes).GetUnknown(guidKey, riid, out ppv);
    HRESULT IMFAttributes.LockStore() => ((IMFAttributes)attributes).LockStore();
    HRESULT IMFAttributes.SetBlob(in Guid guidKey, nint pBuf, uint cbBufSize) => ((IMFAttributes)attributes).SetBlob(guidKey, pBuf, cbBufSize);
    HRESULT IMFAttributes.SetDouble(in Guid guidKey, double fValue) => ((IMFAttributes)attributes).SetDouble(guidKey, fValue);
    HRESULT IMFAttributes.SetGUID(in Guid guidKey, in Guid guidValue) => ((IMFAttributes)attributes).SetGUID(guidKey, guidValue);
    HRESULT IMFAttributes.SetItem(in Guid guidKey, in PROPVARIANT Value) => ((IMFAttributes)attributes).SetItem(guidKey, Value);
    HRESULT IMFAttributes.SetString(in Guid guidKey, PWSTR wszValue) => ((IMFAttributes)attributes).SetString(guidKey, wszValue);
    HRESULT IMFAttributes.SetUINT32(in Guid guidKey, uint unValue) => ((IMFAttributes)attributes).SetUINT32(guidKey, unValue);
    HRESULT IMFAttributes.SetUINT64(in Guid guidKey, ulong unValue) => ((IMFAttributes)attributes).SetUINT64(guidKey, unValue);
    HRESULT IMFAttributes.SetUnknown(in Guid guidKey, nint pUnknown) => ((IMFAttributes)attributes).SetUnknown(guidKey, pUnknown);
    HRESULT IMFAttributes.UnlockStore() => ((IMFAttributes)attributes).UnlockStore();
}
