using CommunityToolkit.Mvvm.ComponentModel;
using OpenAcam.App.Localization;
using OpenAcam.Core.Adb;
using OpenAcam.Core.Protocol;

namespace OpenAcam.App.ViewModels;

public abstract class ViewModelBase : ObservableObject;

/// <summary>A list entry whose text depends on the UI language; <see cref="Refresh"/> after a language change.</summary>
public abstract class LocalizedItem : ObservableObject
{
    public string Display => Describe(Localizer.Instance);

    public void Refresh() => OnPropertyChanged(nameof(Display));

    protected abstract string Describe(Localizer localizer);
}

public sealed class DeviceItem(AdbDevice device) : LocalizedItem
{
    public AdbDevice Device { get; } = device;

    protected override string Describe(Localizer localizer) => Device.State switch
    {
        AdbDeviceState.Unauthorized => localizer.Format("Device_Unauthorized", Device.DisplayName),
        AdbDeviceState.Offline => localizer.Format("Device_Offline", Device.DisplayName),
        AdbDeviceState.NoPermissions => localizer.Format("Device_NoPermissions", Device.DisplayName),
        _ => Device.DisplayName,
    };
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
