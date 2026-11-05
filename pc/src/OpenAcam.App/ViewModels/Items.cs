using CommunityToolkit.Mvvm.ComponentModel;
using OpenAcam.App.Localization;
using OpenAcam.Core.Adb;
using OpenAcam.Core.Connection;
using OpenAcam.Core.Protocol;
using OpenAcam.Media.Windows.Audio;

namespace OpenAcam.App.ViewModels;

public abstract class ViewModelBase : ObservableObject;

/// <summary>A list entry whose text depends on the UI language; <see cref="Refresh"/> after a language change.</summary>
public abstract class LocalizedItem : ObservableObject
{
    public string Display => Describe(Localizer.Instance);

    public void Refresh() => OnPropertyChanged(nameof(Display));

    protected abstract string Describe(Localizer localizer);
}

/// <summary>A phone in the device list, over USB or WiFi.</summary>
public abstract class DeviceItem : LocalizedItem
{
    /// <summary>Identifies the phone across list refreshes, to keep it selected.</summary>
    public abstract string Key { get; }

    public abstract PhoneTransport Transport { get; }

    public abstract bool CanConnect { get; }

    /// <summary>Everything the item shows; the list is only rebuilt when a snapshot changes.</summary>
    public abstract object Snapshot { get; }
}

public sealed class UsbDeviceItem(AdbDevice device) : DeviceItem
{
    public AdbDevice Device { get; } = device;

    public override string Key => $"usb:{Device.Serial}";

    public override PhoneTransport Transport => PhoneTransport.Usb;

    public override bool CanConnect => Device.State == AdbDeviceState.Device;

    public override object Snapshot => Device;

    protected override string Describe(Localizer localizer) => Device.State switch
    {
        AdbDeviceState.Unauthorized => localizer.Format("Device_Unauthorized", Device.DisplayName),
        AdbDeviceState.Offline => localizer.Format("Device_Offline", Device.DisplayName),
        AdbDeviceState.NoPermissions => localizer.Format("Device_NoPermissions", Device.DisplayName),
        // The serial only matters to tell devices apart while something is wrong with them.
        _ => localizer.Format("Device_Usb", Device.Model ?? Device.Serial),
    };
}

/// <summary>Where to reach a phone over WiFi: found by mDNS, remembered from a pairing, or typed in.</summary>
public sealed record WifiTarget(string Name, string Address, int Port, string? PhoneId, bool IsPaired);

public sealed class WifiDeviceItem(WifiTarget target) : DeviceItem
{
    public WifiTarget Target { get; } = target;

    public override string Key => Target.PhoneId is { } id ? $"wifi:{id}" : $"wifi:{Target.Address}";

    public override PhoneTransport Transport => PhoneTransport.Wifi;

    public override bool CanConnect => true;

    public override object Snapshot => Target;

    protected override string Describe(Localizer localizer) => localizer.Format("Device_Wifi", Target.Name, Target.Address);
}

public sealed class CameraItem(CameraCapabilities camera) : LocalizedItem
{
    public CameraCapabilities Camera { get; } = camera;

    protected override string Describe(Localizer localizer)
    {
        var facingKey = $"Facing_{Camera.Facing}";
        var facing = localizer.Contains(facingKey) ? localizer[facingKey] : localizer["Facing_unknown"];
        return localizer.Format("Camera_Name", Camera.Id, facing);
    }
}

public sealed class ResolutionItem(CameraMode mode) : LocalizedItem
{
    public CameraMode Mode { get; } = mode;

    protected override string Describe(Localizer localizer) => localizer.Format("Resolution_Value", Mode.Width, Mode.Height);
}

public sealed class FrameRateItem(int fps) : LocalizedItem
{
    public int Fps { get; } = fps;

    protected override string Describe(Localizer localizer) => localizer.Format("Fps_Value", Fps);
}

public sealed class CodecItem(VideoCodec codec) : LocalizedItem
{
    public VideoCodec Codec { get; } = codec;

    public static string ShortName(VideoCodec codec) => codec == VideoCodec.Mjpeg ? "MJPEG" : "H.264";

    protected override string Describe(Localizer localizer) => localizer[Codec == VideoCodec.Mjpeg ? "Codec_Mjpeg" : "Codec_H264"];
}

public sealed class LanguageItem(AppLanguage language) : LocalizedItem
{
    public AppLanguage Language { get; } = language;

    protected override string Describe(Localizer localizer) => Language switch
    {
        AppLanguage.English => localizer["Language_English"],
        AppLanguage.Spanish => localizer["Language_Spanish"],
        _ => localizer["Language_System"],
    };
}

/// <summary>A white balance preset, by protocol name (docs/protocol.md "Camera controls").</summary>
public sealed class AwbItem(string mode) : LocalizedItem
{
    public string Mode { get; } = mode;

    protected override string Describe(Localizer localizer) =>
        localizer.Contains($"Awb_{Mode}") ? localizer[$"Awb_{Mode}"] : Mode;
}

public sealed class AntibandingItem(string mode) : LocalizedItem
{
    public string Mode { get; } = mode;

    protected override string Describe(Localizer localizer) =>
        localizer.Contains($"Antibanding_{Mode}") ? localizer[$"Antibanding_{Mode}"] : Mode;
}

public sealed class IsoItem(int iso) : LocalizedItem
{
    public int Iso { get; } = iso;

    protected override string Describe(Localizer localizer) => localizer.Format("Iso_Value", Iso);
}

/// <summary>A shutter speed of 1/<see cref="Denominator"/> s.</summary>
public sealed class ShutterItem(int denominator) : LocalizedItem
{
    public int Denominator { get; } = denominator;

    public long ExposureTimeNs => 1_000_000_000L / Denominator;

    protected override string Describe(Localizer localizer) => localizer.Format("Shutter_Value", Denominator);
}

/// <summary>A playback device for the phone's audio; a null <see cref="Device"/> is the default device.</summary>
public sealed class AudioDeviceItem(AudioOutputDevice? device) : LocalizedItem
{
    public AudioOutputDevice? Device { get; } = device;

    protected override string Describe(Localizer localizer) => Device?.Name ?? localizer["Audio_DefaultDevice"];
}
