using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenAcam.App.Localization;
using OpenAcam.App.Settings;
using OpenAcam.App.Streaming;
using OpenAcam.Core.Adb;
using OpenAcam.Core.Protocol;
using OpenAcam.Core.Video;

namespace OpenAcam.App.ViewModels;

public sealed partial class MainViewModel : ViewModelBase, IAsyncDisposable
{
    private static readonly TimeSpan DevicePollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RestartDelay = TimeSpan.FromMilliseconds(400);

    private readonly Localizer localizer = Localizer.Instance;
    private readonly SettingsStore settingsStore;
    private readonly AdbClient? adb;
    private readonly DispatcherTimer devicePoll = new() { Interval = DevicePollInterval };
    private readonly DispatcherTimer statsTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer restartTimer = new() { Interval = RestartDelay };
    private readonly VirtualCameraService virtualCamera = new();
    private AppSettings settings;
    private PhoneController? controller;
    private Func<string> status;
    /// <summary>True while the status only describes the device list, so polling may replace it.</summary>
    private bool statusIsDeviceHint = true;
    private bool updatingSelections;
    private bool polling;

    public MainViewModel(SettingsStore settingsStore, AppSettings settings)
    {
        this.settingsStore = settingsStore;
        this.settings = settings;
        if (AdbLocator.Find() is { } adbPath) adb = new AdbClient(adbPath);

        Codecs = [new CodecItem(VideoCodec.Mjpeg), new CodecItem(VideoCodec.H264)];
        Languages = [new LanguageItem(AppLanguage.System), new LanguageItem(AppLanguage.English), new LanguageItem(AppLanguage.Spanish)];

        updatingSelections = true;
        SelectedCodec = Codecs.First(c => c.Codec == settings.Codec);
        JpegQuality = settings.JpegQuality;
        BitrateMbps = settings.BitrateMbps;
        Rotation = settings.Rotation;
        Mirror = settings.Mirror;
        SelectedLanguage = Languages.First(l => l.Language == Localizer.ParseLanguage(settings.Language));
        updatingSelections = false;

        status = () => localizer[adb is null ? "Status_AdbMissing" : "Status_NoDevice"];
        StatusText = status();
        StatsText = "";
        localizer.LanguageChanged += OnLanguageChanged;

        virtualCamera.Rotation = Rotation;
        virtualCamera.Mirror = Mirror;
        virtualCamera.StateChanged += () => Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(VirtualCameraText)));
        _ = virtualCamera.StartAsync();

        devicePoll.Tick += async (_, _) => await PollDevicesAsync();
        statsTimer.Tick += (_, _) => UpdateStats();
        restartTimer.Tick += async (_, _) =>
        {
            restartTimer.Stop();
            await StartStreamAsync();
        };
        if (adb is not null)
        {
            devicePoll.Start();
            _ = PollDevicesAsync();
        }
    }

    /// <summary>Raised on the decoding thread. The handler owns the frame and must dispose it.</summary>
    public event Action<Nv12Frame>? FrameReady;

    /// <summary>Raised on the UI thread when the preview should go blank.</summary>
    public event Action? PreviewCleared;

    public ObservableCollection<DeviceItem> Devices { get; } = [];

    public ObservableCollection<CameraItem> Cameras { get; } = [];

    public ObservableCollection<ResolutionItem> Resolutions { get; } = [];

    public ObservableCollection<FrameRateItem> FrameRates { get; } = [];

    public IReadOnlyList<CodecItem> Codecs { get; }

    public IReadOnlyList<LanguageItem> Languages { get; }

    [ObservableProperty]
    public partial DeviceItem? SelectedDevice { get; set; }

    [ObservableProperty]
    public partial CameraItem? SelectedCamera { get; set; }

    [ObservableProperty]
    public partial ResolutionItem? SelectedResolution { get; set; }

    [ObservableProperty]
    public partial FrameRateItem? SelectedFrameRate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMjpeg))]
    public partial CodecItem SelectedCodec { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QualityText))]
    public partial int JpegQuality { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BitrateText))]
    public partial int BitrateMbps { get; set; }

    [ObservableProperty]
    public partial LanguageItem SelectedLanguage { get; set; }

    [ObservableProperty]
    public partial int Rotation { get; set; }

    [ObservableProperty]
    public partial bool Mirror { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectText), nameof(CanEditDevice))]
    [NotifyCanExecuteChangedFor(nameof(ToggleStreamCommand))]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StreamText))]
    public partial bool IsStreaming { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditDevice))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; }

    [ObservableProperty]
    public partial string StatsText { get; set; }

    public string ConnectText => localizer[IsConnected ? "Disconnect" : "Connect"];

    public string StreamText => localizer[IsStreaming ? "Stop" : "Start"];

    public string QualityText => localizer.Format("Quality_Label", JpegQuality);

    public string BitrateText => localizer.Format("Bitrate_Label", BitrateMbps);

    public bool IsMjpeg => SelectedCodec.Codec == VideoCodec.Mjpeg;

    public bool CanEditDevice => !IsConnected && !IsBusy;

    public string VirtualCameraText => virtualCamera.State switch
    {
        VirtualCameraState.Starting => localizer["VirtualCamera_Starting"],
        VirtualCameraState.Ready when virtualCamera.Consumers > 0 => localizer.Format("VirtualCamera_InUse", virtualCamera.Consumers),
        VirtualCameraState.Ready => localizer["VirtualCamera_Ready"],
        VirtualCameraState.NotInstalled => localizer["VirtualCamera_NotInstalled"],
        VirtualCameraState.AccessDenied => localizer["VirtualCamera_AccessDenied"],
        _ => localizer.Format("VirtualCamera_Failed", virtualCamera.Error),
    };

    public async ValueTask DisposeAsync()
    {
        devicePoll.Stop();
        statsTimer.Stop();
        restartTimer.Stop();
        localizer.LanguageChanged -= OnLanguageChanged;
        await DisconnectAsync();
        await Task.Run(virtualCamera.Dispose);
    }

    [RelayCommand]
    private Task RefreshDevicesAsync() => PollDevicesAsync();

    [RelayCommand(CanExecute = nameof(CanToggleConnection))]
    private async Task ToggleConnectionAsync()
    {
        if (controller is null)
        {
            await ConnectAsync();
        }
        else
        {
            await DisconnectAsync();
            await PollDevicesAsync(force: true);
        }
    }

    private bool CanToggleConnection() => controller is not null || SelectedDevice?.Device.State == AdbDeviceState.Device;

    [RelayCommand(CanExecute = nameof(IsConnected))]
    private async Task ToggleStreamAsync()
    {
        if (IsStreaming) await StopStreamAsync();
        else await StartStreamAsync();
    }

    [RelayCommand]
    private void Rotate() => Rotation = (Rotation + 90) % 360;

    partial void OnSelectedDeviceChanged(DeviceItem? value) => ToggleConnectionCommand.NotifyCanExecuteChanged();

    partial void OnSelectedCameraChanged(CameraItem? value)
    {
        if (updatingSelections) return;
        RebuildResolutions();
        OnStreamSettingChanged();
    }

    partial void OnSelectedCodecChanged(CodecItem value)
    {
        if (updatingSelections) return;
        RebuildResolutions();
        OnStreamSettingChanged();
    }

    partial void OnSelectedResolutionChanged(ResolutionItem? value)
    {
        if (updatingSelections) return;
        RebuildFrameRates();
        OnStreamSettingChanged();
    }

    partial void OnSelectedFrameRateChanged(FrameRateItem? value)
    {
        if (!updatingSelections) OnStreamSettingChanged();
    }

    partial void OnJpegQualityChanged(int value)
    {
        if (!updatingSelections && IsMjpeg) OnStreamSettingChanged();
    }

    partial void OnBitrateMbpsChanged(int value)
    {
        if (!updatingSelections && !IsMjpeg) OnStreamSettingChanged();
    }

    partial void OnRotationChanged(int value)
    {
        virtualCamera.Rotation = value;
        SaveSettings();
    }

    partial void OnMirrorChanged(bool value)
    {
        virtualCamera.Mirror = value;
        SaveSettings();
    }

    partial void OnSelectedLanguageChanged(LanguageItem value)
    {
        if (updatingSelections) return;
        localizer.Apply(value.Language);
        SaveSettings();
    }

    private async Task PollDevicesAsync() => await PollDevicesAsync(force: false);

    private async Task PollDevicesAsync(bool force)
    {
        if (adb is null || controller is not null || IsBusy || polling) return;
        polling = true;
        try
        {
            var devices = await adb.GetDevicesAsync(CancellationToken.None);
            if (controller is not null) return;
            UpdateDevices(devices, force);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Trace.TraceWarning($"adb devices failed: {e.Message}");
        }
        finally
        {
            polling = false;
        }
    }

    private void UpdateDevices(IReadOnlyList<AdbDevice> devices, bool force)
    {
        bool changed = !devices.SequenceEqual(Devices.Select(d => d.Device));
        if (changed)
        {
            var selectedSerial = SelectedDevice?.Device.Serial;
            Devices.Clear();
            foreach (var device in devices) Devices.Add(new DeviceItem(device));
            SelectedDevice = Devices.FirstOrDefault(d => d.Device.Serial == selectedSerial)
                ?? Devices.FirstOrDefault(d => d.Device.State == AdbDeviceState.Device)
                ?? Devices.FirstOrDefault();
        }
        if (changed || force || statusIsDeviceHint)
        {
            statusIsDeviceHint = true;
            SetStatus(() => SelectedDevice switch
            {
                null => localizer["Status_NoDevice"],
                { Device.State: AdbDeviceState.Device } => localizer["Status_Ready"],
                _ => localizer["Status_Unauthorized"],
            });
        }
        ToggleConnectionCommand.NotifyCanExecuteChanged();
    }

    private async Task ConnectAsync()
    {
        if (adb is null || SelectedDevice is not { Device.State: AdbDeviceState.Device } device) return;
        IsBusy = true;
        statusIsDeviceHint = false;
        SetStatus(() => localizer["Status_Connecting"]);
        try
        {
            var connected = await PhoneController.ConnectAsync(adb, device.Device.Serial, CancellationToken.None);
            controller = connected;
            connected.FrameDecoded += frame =>
            {
                virtualCamera.Publish(frame);
                if (FrameReady is { } handler) handler(frame);
                else frame.Dispose();
            };
            connected.StreamFailed += error => Dispatcher.UIThread.Post(() => OnStreamFailed(connected, error));
            connected.Disconnected += reason =>
            {
                Trace.TraceInformation($"Phone disconnected: {reason?.Message}");
                Dispatcher.UIThread.Post(() => _ = OnDisconnectedAsync(connected));
            };
            IsConnected = true;
            ToggleConnectionCommand.NotifyCanExecuteChanged();
            var phone = connected.Phone;
            SetStatus(() => localizer.Format("Status_Connected", phone.Manufacturer, phone.Model));
            BuildCameraList(connected.Capabilities);
            await StartStreamAsync();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            SetError(e);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task DisconnectAsync()
    {
        var current = controller;
        if (current is null) return;
        controller = null;
        restartTimer.Stop();
        statsTimer.Stop();
        IsStreaming = false;
        IsConnected = false;
        StatsText = "";
        updatingSelections = true;
        Cameras.Clear();
        Resolutions.Clear();
        FrameRates.Clear();
        updatingSelections = false;
        PreviewCleared?.Invoke();
        ToggleConnectionCommand.NotifyCanExecuteChanged();
        await current.DisposeAsync();
    }

    private async Task OnDisconnectedAsync(PhoneController source)
    {
        if (controller != source) return;
        await DisconnectAsync();
        statusIsDeviceHint = false;
        SetStatus(() => localizer["Status_Disconnected"]);
    }

    private void OnStreamFailed(PhoneController source, PhoneException error)
    {
        if (controller != source) return;
        IsStreaming = false;
        statsTimer.Stop();
        StatsText = "";
        PreviewCleared?.Invoke();
        SetError(error);
    }

    private async Task StartStreamAsync()
    {
        if (controller is not { } current || BuildRequest() is not { } request) return;
        statusIsDeviceHint = false;
        SetStatus(() => localizer["Status_Starting"]);
        try
        {
            var effective = await current.StartAsync(request, CancellationToken.None);
            if (controller != current) return;
            IsStreaming = true;
            current.Statistics.TakeSnapshot();
            statsTimer.Start();
            SelectEffectiveFrameRate(effective.Fps);
            SetStatus(() => localizer.Format("Status_Streaming", effective.Width, effective.Height, effective.Fps, CodecItem.ShortName(effective.Codec)));
            SaveSettings();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            IsStreaming = false;
            SetError(e);
        }
    }

    private async Task StopStreamAsync()
    {
        if (controller is not { } current) return;
        restartTimer.Stop();
        statsTimer.Stop();
        IsStreaming = false;
        StatsText = "";
        PreviewCleared?.Invoke();
        try
        {
            await current.StopAsync(CancellationToken.None);
            SetStatus(() => localizer["Status_Stopped"]);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            SetError(e);
        }
    }

    private StreamConfig? BuildRequest()
    {
        if (SelectedCamera is null || SelectedResolution is null || SelectedFrameRate is null) return null;
        return new StreamConfig(
            SelectedCamera.Camera.Id,
            SelectedResolution.Mode.Width,
            SelectedResolution.Mode.Height,
            SelectedFrameRate.Fps,
            SelectedCodec.Codec,
            JpegQuality,
            BitrateMbps * 1_000_000);
    }

    private void OnStreamSettingChanged()
    {
        SaveSettings();
        if (!IsStreaming) return;
        restartTimer.Stop();
        restartTimer.Start();
    }

    private void BuildCameraList(Capabilities capabilities)
    {
        updatingSelections = true;
        try
        {
            Cameras.Clear();
            foreach (var camera in capabilities.Cameras) Cameras.Add(new CameraItem(camera));
            SelectedCamera = Cameras.FirstOrDefault(c => c.Camera.Id == settings.CameraId) ?? Cameras.FirstOrDefault();
            RebuildResolutions();
        }
        finally
        {
            updatingSelections = false;
        }
    }

    /// <summary>Lists the sizes the selected camera offers for the selected codec, keeping the current size if possible.</summary>
    private void RebuildResolutions()
    {
        var previous = SelectedResolution is { } current ? (current.Mode.Width, current.Mode.Height) : (settings.Width, settings.Height);
        var wasUpdating = updatingSelections;
        updatingSelections = true;
        try
        {
            Resolutions.Clear();
            foreach (var mode in SelectedCamera?.Camera.Modes ?? [])
            {
                if (mode.FrameRates(SelectedCodec.Codec).Count > 0) Resolutions.Add(new ResolutionItem(mode));
            }
            SelectedResolution = Resolutions.FirstOrDefault(r => (r.Mode.Width, r.Mode.Height) == previous)
                ?? Resolutions.FirstOrDefault(r => r.Mode is { Width: 1280, Height: 720 })
                ?? Resolutions.FirstOrDefault();
            RebuildFrameRates();
        }
        finally
        {
            updatingSelections = wasUpdating;
        }
    }

    /// <summary>Lists the frame rates of the selected size and codec, keeping the closest one not above the current.</summary>
    private void RebuildFrameRates()
    {
        var previous = SelectedFrameRate?.Fps ?? settings.Fps;
        var wasUpdating = updatingSelections;
        updatingSelections = true;
        try
        {
            FrameRates.Clear();
            foreach (var fps in SelectedResolution?.Mode.FrameRates(SelectedCodec.Codec) ?? []) FrameRates.Add(new FrameRateItem(fps));
            SelectedFrameRate = FrameRates.FirstOrDefault(f => f.Fps == previous)
                ?? FrameRates.Where(f => f.Fps <= previous).MaxBy(f => f.Fps)
                ?? FrameRates.LastOrDefault();
        }
        finally
        {
            updatingSelections = wasUpdating;
        }
    }

    private void SelectEffectiveFrameRate(int fps)
    {
        if (SelectedFrameRate?.Fps == fps || FrameRates.FirstOrDefault(f => f.Fps == fps) is not { } item) return;
        updatingSelections = true;
        SelectedFrameRate = item;
        updatingSelections = false;
    }

    private void UpdateStats()
    {
        if (controller is null || !IsStreaming) return;
        var stats = controller.Statistics.TakeSnapshot();
        StatsText = localizer.Format("Stats", stats.ReceivedFps, stats.DecodedFps, stats.MegabitsPerSecond, stats.AverageDecodeMs, stats.DroppedFrames);
    }

    private void SaveSettings()
    {
        if (updatingSelections) return;
        settings = settings with
        {
            Language = Localizer.ToSettingValue(SelectedLanguage.Language),
            CameraId = SelectedCamera?.Camera.Id ?? settings.CameraId,
            Width = SelectedResolution?.Mode.Width ?? settings.Width,
            Height = SelectedResolution?.Mode.Height ?? settings.Height,
            Fps = SelectedFrameRate?.Fps ?? settings.Fps,
            Codec = SelectedCodec.Codec,
            JpegQuality = JpegQuality,
            BitrateMbps = BitrateMbps,
            Rotation = Rotation,
            Mirror = Mirror,
        };
        settingsStore.Save(settings);
    }

    private void SetStatus(Func<string> text)
    {
        status = text;
        StatusText = text();
    }

    private void SetError(Exception e)
    {
        statusIsDeviceHint = false;
        SetStatus(() => DescribeError(e));
    }

    private string DescribeError(Exception e)
    {
        if (e is PhoneException phone && localizer.Contains($"Error_{phone.Code}"))
        {
            return localizer.Format($"Error_{phone.Code}", phone.Message);
        }
        return localizer.Format("Error_generic", e.Message);
    }

    private void OnLanguageChanged()
    {
        foreach (var item in Devices) item.Refresh();
        foreach (var item in Cameras) item.Refresh();
        foreach (var item in Resolutions) item.Refresh();
        foreach (var item in FrameRates) item.Refresh();
        foreach (var item in Codecs) item.Refresh();
        foreach (var item in Languages) item.Refresh();
        OnPropertyChanged(nameof(ConnectText));
        OnPropertyChanged(nameof(StreamText));
        OnPropertyChanged(nameof(QualityText));
        OnPropertyChanged(nameof(BitrateText));
        OnPropertyChanged(nameof(VirtualCameraText));
        StatusText = status();
        UpdateStats();
    }
}
