using System.Runtime.InteropServices;
using DirectN;
using DirectN.Extensions;
using DirectN.Extensions.Com;

namespace OpenAcam.Media.Windows.Audio;

/// <summary>An active playback device, by its Core Audio endpoint id.</summary>
public sealed record AudioOutputDevice(string Id, string Name);

/// <summary>Lists playback devices: speakers, headphones and virtual cables such as "CABLE Input".</summary>
public static class AudioOutputs
{
    internal static readonly Guid MMDeviceEnumeratorClsid = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    /// <summary>PKEY_Device_FriendlyName (functiondiscoverykeys_devpkey.h).</summary>
    private static readonly PROPERTYKEY FriendlyName = new() { fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 14 };

    public static IReadOnlyList<AudioOutputDevice> List()
    {
        ComRuntime.EnsureComInitialized();
        using var enumerator = ComObject<IMMDeviceEnumerator>.CoCreate(MMDeviceEnumeratorClsid)
            ?? throw new InvalidOperationException("Core Audio is not available");
        enumerator.Object.EnumAudioEndpoints(EDataFlow.eRender, DEVICE_STATE.DEVICE_STATE_ACTIVE, out var collection).ThrowOnError();
        using var devices = new ComObject<IMMDeviceCollection>(collection);
        devices.Object.GetCount(out var count).ThrowOnError();
        var result = new List<AudioOutputDevice>((int)count);
        for (uint i = 0; i < count; i++)
        {
            devices.Object.Item(i, out var item).ThrowOnError();
            using var device = new ComObject<IMMDevice>(item);
            result.Add(new AudioOutputDevice(GetId(device.Object), GetName(device.Object)));
        }
        return result;
    }

    internal static string GetId(IMMDevice device)
    {
        device.GetId(out var id).ThrowOnError();
        try
        {
            return id.ToString() ?? "";
        }
        finally
        {
            Marshal.FreeCoTaskMem(id.Value);
        }
    }

    private static string GetName(IMMDevice device)
    {
        device.OpenPropertyStore(0 /* STGM_READ */, out var store).ThrowOnError();
        using var properties = new ComObject<IPropertyStore>(store);
        var key = FriendlyName;
        properties.Object.GetValue(in key, out var value).ThrowOnError();
        try
        {
            return Marshal.PtrToStringUni(value.Anonymous.Anonymous.Anonymous.pwszVal.Value) ?? "";
        }
        finally
        {
            Functions.PropVariantClear(ref value);
        }
    }
}
