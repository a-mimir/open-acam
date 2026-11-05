using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenAcam.App.Localization;
using OpenAcam.App.Settings;
using OpenAcam.App.Streaming;
using OpenAcam.Core.Adb;
using OpenAcam.Core.Connection;
using OpenAcam.Core.Discovery;
using OpenAcam.Core.Protocol;
using OpenAcam.Core.Video;
using OpenAcam.Media.Windows.Audio;

namespace OpenAcam.App.ViewModels;

public sealed partial class MainViewModel : ViewModelBase, IAsyncDisposable
{
    private static readonly TimeSpan DevicePollInterval = TimeSpan.FromSeconds(2);
    private const string CableDownloadUrl = "https://vb-audio.com/Cable/";
    private static readonly TimeSpan WifiBrowseInterval = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan WifiBrowseDuration = TimeSpan.FromSeconds(1.5);
    /// <summary>A phone that misses a few browses (lossy multicast) stays listed for this long.</summary>
    private static readonly TimeSpan WifiForgetAfter = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan RestartDelay = TimeSpan.FromMilliseconds(400);

    private readonly Localizer localizer = Localizer.Instance;
    private readonly SettingsStore settingsStore;
    private readonly AdbClient? adb;
    private readonly DispatcherTimer devicePoll = new() { Interval = DevicePollInterval };
    private readonly DispatcherTimer wifiBrowse = new() { Interval = WifiBrowseInterval };
    private readonly DispatcherTimer levelTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    /// <summary>Notices a virtual cable installed (or removed) while the app runs.</summary>
    private readonly DispatcherTimer audioDevicePoll = new() { Interval = TimeSpan.FromSeconds(3) };
    /// <summary>The output as saved in the settings (see <see cref="AppSettings.AudioDeviceId"/>).</summary>
    private string? audioDeviceSetting;
    private string? audioDevicesSignature;
    /// <summary>Audio start and stop requests run one at a time, in order.</summary>
    private readonly SemaphoreSlim audioGate = new(1, 1);
    private Func<string> audioStatus = () => "";
    private readonly DispatcherTimer statsTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer restartTimer = new() { Interval = RestartDelay };
    private readonly VirtualCameraService virtualCamera = new();
    private AppSettings settings;
    private PhoneController? controller;
    /// <summary><see cref="AppSettings.ControlsKey"/> of the running stream.</summary>
    private string? controlsKey;
    private Func<string> status;
    /// <summary>True while the status only describes the device list, so polling may replace it.</summary>
    private bool statusIsDeviceHint = true;
    private bool updatingSelections;
    private bool polling;
    private bool browsing;
    private IReadOnlyList<AdbDevice> usbDevices = [];
    /// <summary>Phones found by mDNS, by phone id (or address), with the time they last answered.</summary>
    private readonly Dictionary<string, (DiscoveredPhone Phone, long SeenAt)> discovered = [];
    /// <summary>Addresses typed in this session.</summary>
    private readonly List<string> manualAddresses = [];

    public MainViewModel(SettingsStore settingsStore, AppSettings settings)
    {
        this.settingsStore = settingsStore;
        this.settings = settings;
        if (AdbLocator.Find() is { } adbPath) adb = new AdbClient(adbPath);

        Codecs = [new CodecItem(VideoCodec.Mjpeg), new CodecItem(VideoCodec.H264)];
        Languages = [new LanguageItem(AppLanguage.System), new LanguageItem(AppLanguage.English), new LanguageItem(AppLanguage.Spanish)];

        updatingSelections = true;
        SelectedCodec = Codecs.First(c => c.Codec == settings.UsbCodec);
        JpegQuality = settings.JpegQuality;
        BitrateMbps = settings.BitrateMbps;
        Rotation = settings.Rotation;
        Mirror = settings.Mirror;
        SelectedLanguage = Languages.First(l => l.Language == Localizer.ParseLanguage(settings.Language));
        AudioEnabled = settings.AudioEnabled;
        NoiseSuppression = settings.NoiseSuppression;
        audioDeviceSetting = settings.AudioDeviceId;
        LoadAudioDevices(force: true);
        updatingSelections = false;

        status = () => localizer[adb is null ? "Status_AdbMissing" : "Status_NoDevice"];
        StatusText = status();
        ClearStats();
        ShowStreamTab = true;
        StreamSummaryText = "";
        TransportText = "";
        Pin = "";
        ManualAddress = "";
        AudioStatusText = "";
        localizer.LanguageChanged += OnLanguageChanged;

        Controls.Confirmed += SaveControls;

        virtualCamera.Rotation = Rotation;
        virtualCamera.Mirror = Mirror;
        virtualCamera.StateChanged += () => Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(VirtualCameraText)));
        _ = virtualCamera.StartAsync();

        devicePoll.Tick += async (_, _) => await PollUsbAsync();
        wifiBrowse.Tick += async (_, _) => await BrowseWifiAsync();
        statsTimer.Tick += (_, _) => UpdateStats();
        levelTimer.Tick += (_, _) => UpdateAudioLevel();
        audioDevicePoll.Tick += (_, _) => LoadAudioDevices(force: false);
        restartTimer.Tick += async (_, _) =>
        {
            restartTimer.Stop();
            await StartStreamAsync();
        };
        // The first USB poll builds the list, so a phone on USB is preferred over the same phone on WiFi.
        if (adb is not null)
        {
            devicePoll.Start();
            _ = PollUsbAsync(force: true);
        }
        else
        {
            RebuildDevices(force: true);
        }
        wifiBrowse.Start();
        _ = BrowseWifiAsync();
        audioDevicePoll.Start();
    }

    /// <summary>Raised on the decoding thread. The handler owns the frame and must dispose it.</summary>
    public event Action<Nv12Frame>? FrameReady;

    /// <summary>Raised on the UI thread when the PIN box appears, so the view can focus it.</summary>
    public event Action? PinRequested;

    /// <summary>Raised on the UI thread when the preview should go blank.</summary>
    public event Action? PreviewCleared;

    public ObservableCollection<DeviceItem> Devices { get; } = [];

    public ObservableCollection<CameraItem> Cameras { get; } = [];

    public ObservableCollection<ResolutionItem> Resolutions { get; } = [];

    public ObservableCollection<FrameRateItem> FrameRates { get; } = [];

    public IReadOnlyList<CodecItem> Codecs { get; }

    public IReadOnlyList<LanguageItem> Languages { get; }

    public CameraControlsViewModel Controls { get; } = new();

    public ObservableCollection<AudioDeviceItem> AudioDevices { get; } = [];

    /// <summary>Plays the phone's microphone on the PC while connected.</summary>
    [ObservableProperty]
    public partial bool AudioEnabled { get; set; }

    /// <summary>A virtual audio cable is installed; without one the microphone option is off and disabled.</summary>
    [ObservableProperty]
    public partial bool HasVirtualCable { get; set; }

    [ObservableProperty]
    public partial AudioDeviceItem? SelectedAudioDevice { get; set; }

    [ObservableProperty]
    public partial bool NoiseSuppression { get; set; }

    [ObservableProperty]
    public partial bool IsAudioActive { get; set; }

    /// <summary>Recent peak level, 0 at -60 dBFS and below, 1 at 0 dBFS.</summary>
    [ObservableProperty]
    public partial double AudioLevel { get; set; }

    [ObservableProperty]
    public partial string AudioStatusText { get; set; }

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
    [NotifyPropertyChangedFor(nameof(ConnectText), nameof(CanEditDevice), nameof(ShowPreviewHint))]
    [NotifyCanExecuteChangedFor(nameof(ToggleStreamCommand))]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StreamText), nameof(ShowPreviewHint))]
    public partial bool IsStreaming { get; set; }

    /// <summary>Connected but not streaming: the video area explains how to start.</summary>
    public bool ShowPreviewHint => IsConnected && !IsStreaming;

    // Sidebar sections, one shown at a time (radio buttons).
    [ObservableProperty]
    public partial bool ShowStreamTab { get; set; }

    [ObservableProperty]
    public partial bool ShowCameraTab { get; set; }

    [ObservableProperty]
    public partial bool ShowAudioTab { get; set; }

    [ObservableProperty]
    public partial bool ShowAppTab { get; set; }

    /// <summary>"1280 × 720 · 30 fps · MJPEG" while streaming.</summary>
    [ObservableProperty]
    public partial string StreamSummaryText { get; set; }

    /// <summary>"USB" or "Wi-Fi" while connected.</summary>
    [ObservableProperty]
    public partial string TransportText { get; set; }

    [ObservableProperty]
    public partial string StatReceived { get; set; }

    [ObservableProperty]
    public partial string StatDecoded { get; set; }

    [ObservableProperty]
    public partial string StatBitrate { get; set; }

    [ObservableProperty]
    public partial string StatDecodeTime { get; set; }

    [ObservableProperty]
    public partial string StatDropped { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditDevice))]
    [NotifyCanExecuteChangedFor(nameof(PairCommand), nameof(AddAddressCommand), nameof(ForgetDeviceCommand))]
    public partial bool IsBusy { get; set; }

    /// <summary>The USB phone lacks the phone app and the installer put an APK next to this app.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallPhoneAppCommand))]
    public partial bool CanInstallPhoneApp { get; set; }

    /// <summary>The selected phone is a WiFi phone this PC remembers (paired or typed in).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ForgetDeviceCommand))]
    public partial bool CanForgetSelected { get; set; }

    /// <summary>The selected WiFi phone asked for its PIN.</summary>
    [ObservableProperty]
    public partial bool IsPinNeeded { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PairCommand))]
    public partial string Pin { get; set; }

    /// <summary>A WiFi address typed by the user, for networks where mDNS does not get through.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddAddressCommand))]
    public partial string ManualAddress { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; }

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
        wifiBrowse.Stop();
        levelTimer.Stop();
        audioDevicePoll.Stop();
        statsTimer.Stop();
        restartTimer.Stop();
        localizer.LanguageChanged -= OnLanguageChanged;
        await DisconnectAsync();
        await Task.Run(virtualCamera.Dispose);
    }

    [RelayCommand]
    private async Task RefreshDevicesAsync()
    {
        LoadAudioDevices(force: true);
        await PollUsbAsync(force: true);
        await BrowseWifiAsync();
    }

    [RelayCommand(CanExecute = nameof(CanToggleConnection))]
    private async Task ToggleConnectionAsync()
    {
        if (controller is null)
        {
            await ConnectAsync(pin: null);
        }
        else
        {
            await DisconnectAsync();
            await PollUsbAsync(force: true);
        }
    }

    private bool CanToggleConnection() => controller is not null || SelectedDevice?.CanConnect == true;

    [RelayCommand(CanExecute = nameof(CanPair))]
    private Task PairAsync() => ConnectAsync(Pin.Trim());

    private bool CanPair() => !IsBusy && Pin.Trim() is { Length: 6 } pin && pin.All(char.IsAsciiDigit);

    [RelayCommand(CanExecute = nameof(CanAddAddress))]
    private void AddAddress()
    {
        if (!TryParseAddress(ManualAddress, out var address)) return;
        var text = address.ToString();
        if (!manualAddresses.Contains(text)) manualAddresses.Add(text);
        ManualAddress = "";
        RebuildDevices(force: true);
        SelectedDevice = Devices.OfType<WifiDeviceItem>().FirstOrDefault(d => d.Target.Address == text) ?? SelectedDevice;
        _ = BrowseWifiAsync();
    }

    private bool CanAddAddress() => !IsBusy && TryParseAddress(ManualAddress, out _);

    /// <summary>The phone app the installer ships (installer/OpenACam.iss).</summary>
    private static string BundledApkPath => Path.Combine(AppContext.BaseDirectory, "phone", "OpenACam.apk");

    /// <summary>Installs the bundled phone app over USB, then connects.</summary>
    [RelayCommand(CanExecute = nameof(CanInstallApp))]
    private async Task InstallPhoneAppAsync()
    {
        if (adb is null || SelectedDevice is not UsbDeviceItem usb) return;
        IsBusy = true;
        statusIsDeviceHint = false;
        SetStatus(() => localizer["Status_InstallingApp"]);
        try
        {
            await adb.InstallAppAsync(usb.Device.Serial, BundledApkPath, CancellationToken.None);
            CanInstallPhoneApp = false;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            SetError(e);
            return;
        }
        finally
        {
            IsBusy = false;
        }
        await ConnectAsync(pin: null);
    }

    private bool CanInstallApp() => CanInstallPhoneApp && !IsBusy;

    /// <summary>Removes the pairing (token and pinned certificate) and the typed address of the selected WiFi phone.</summary>
    [RelayCommand(CanExecute = nameof(CanForgetDevice))]
    private void ForgetDevice()
    {
        if (SelectedDevice is not WifiDeviceItem { Target: var target }) return;
        manualAddresses.Remove(target.Address);
        SavePairings(settings.PairedPhones.Where(p => !IsPairingOf(p, target)));
        RebuildDevices(force: true);
        statusIsDeviceHint = false;
        SetStatus(() => localizer.Format("Status_Forgotten", target.Name));
    }

    private bool CanForgetDevice() => CanForgetSelected && !IsBusy && controller is null;

    private bool IsRemembered(DeviceItem? device) => device is WifiDeviceItem { Target: var target }
        && (manualAddresses.Contains(target.Address) || settings.PairedPhones.Any(p => IsPairingOf(p, target)));

    private static bool IsPairingOf(PairedPhone pairing, WifiTarget target) =>
        target.PhoneId is null ? pairing.LastAddress == target.Address : pairing.PhoneId == target.PhoneId;

    [RelayCommand(CanExecute = nameof(IsConnected))]
    private async Task ToggleStreamAsync()
    {
        if (IsStreaming) await StopStreamAsync();
        else await StartStreamAsync();
    }

    [RelayCommand]
    private void Rotate() => Rotation = (Rotation + 90) % 360;

    partial void OnSelectedDeviceChanged(DeviceItem? oldValue, DeviceItem? newValue)
    {
        ToggleConnectionCommand.NotifyCanExecuteChanged();
        CanForgetSelected = IsRemembered(newValue);
        // List refreshes replace the items; only a different phone resets the PIN box and the codec.
        if (oldValue?.Key == newValue?.Key) return;
        IsPinNeeded = false;
        CanInstallPhoneApp = false;
        Pin = "";
        if (controller is not null || newValue is null) return;
        // Each transport keeps its own codec: MJPEG suits USB, H.264 suits WiFi.
        var codec = newValue.Transport == PhoneTransport.Wifi ? settings.WifiCodec : settings.UsbCodec;
        updatingSelections = true;
        SelectedCodec = Codecs.First(c => c.Codec == codec);
        updatingSelections = false;
        if (statusIsDeviceHint) ShowDeviceHint();
    }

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

    private async Task PollUsbAsync() => await PollUsbAsync(force: false);

    private async Task PollUsbAsync(bool force)
    {
        if (adb is null || controller is not null || IsBusy || polling) return;
        polling = true;
        try
        {
            var devices = await adb.GetDevicesAsync(CancellationToken.None);
            if (controller is not null) return;
            usbDevices = devices;
            RebuildDevices(force);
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

    private async Task BrowseWifiAsync()
    {
        if (controller is not null || IsBusy || browsing) return;
        browsing = true;
        try
        {
            var known = settings.PairedPhones.Select(p => p.LastAddress).Concat(manualAddresses)
                .Select(a => IPAddress.TryParse(a, out var address) ? address : null)
                .OfType<IPAddress>()
                .ToList();
            var phones = await MdnsBrowser.BrowseAsync(known, WifiBrowseDuration, CancellationToken.None);
            if (controller is not null) return;
            var now = Environment.TickCount64;
            foreach (var phone in phones) discovered[phone.PhoneId ?? phone.Address.ToString()] = (phone, now);
            var stale = discovered.Where(d => now - d.Value.SeenAt > WifiForgetAfter.TotalMilliseconds).Select(d => d.Key).ToList();
            foreach (var key in stale) discovered.Remove(key);
            RebuildDevices(force: false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Trace.TraceWarning($"WiFi browse failed: {e.Message}");
        }
        finally
        {
            browsing = false;
        }
    }

    /// <summary>USB devices, then WiFi phones: found by mDNS, paired before (at their last address), or typed in.</summary>
    private void RebuildDevices(bool force)
    {
        if (controller is not null) return;
        var wifi = new List<WifiTarget>();
        foreach (var (phone, _) in discovered.Values)
        {
            var pairing = settings.PairedPhones.FirstOrDefault(p => p.PhoneId == phone.PhoneId);
            var name = pairing?.Name ?? phone.Model ?? phone.Name;
            wifi.Add(new WifiTarget(name, phone.Address.ToString(), phone.Port, phone.PhoneId, pairing?.Token is not null));
        }
        foreach (var pairing in settings.PairedPhones)
        {
            if (pairing.LastAddress is null || wifi.Any(t => t.PhoneId == pairing.PhoneId)) continue;
            wifi.Add(new WifiTarget(pairing.Name, pairing.LastAddress, ProtocolConstants.WifiPort, pairing.PhoneId, pairing.Token is not null));
        }
        foreach (var address in manualAddresses)
        {
            if (!wifi.Any(t => t.Address == address)) wifi.Add(new WifiTarget(address, address, ProtocolConstants.WifiPort, null, false));
        }
        var items = usbDevices.Select(d => (DeviceItem)new UsbDeviceItem(d)).Concat(wifi.Select(t => new WifiDeviceItem(t))).ToList();

        bool changed = !items.Select(i => i.Snapshot).SequenceEqual(Devices.Select(d => d.Snapshot));
        if (changed)
        {
            var previous = SelectedDevice;
            Devices.Clear();
            foreach (var item in items) Devices.Add(item);
            SelectedDevice = Devices.FirstOrDefault(d => d.Key == previous?.Key)
                // A typed address becomes a discovered phone once it answers mDNS.
                ?? (previous is WifiDeviceItem old ? Devices.OfType<WifiDeviceItem>().FirstOrDefault(d => d.Target.Address == old.Target.Address) : null)
                ?? Devices.FirstOrDefault(d => d is UsbDeviceItem { CanConnect: true })
                ?? Devices.FirstOrDefault(d => d.CanConnect)
                ?? Devices.FirstOrDefault();
        }
        if (changed || force || statusIsDeviceHint) ShowDeviceHint();
        CanForgetSelected = IsRemembered(SelectedDevice);
        ToggleConnectionCommand.NotifyCanExecuteChanged();
        ForgetDeviceCommand.NotifyCanExecuteChanged();
    }

    private void ShowDeviceHint()
    {
        statusIsDeviceHint = true;
        SetStatus(() => SelectedDevice switch
        {
            null => localizer[adb is null ? "Status_AdbMissing" : "Status_NoDevice"],
            UsbDeviceItem { CanConnect: false } => localizer["Status_Unauthorized"],
            WifiDeviceItem { Target.IsPaired: false } => localizer["Status_ReadyNewWifi"],
            _ => localizer["Status_Ready"],
        });
    }

    private async Task ConnectAsync(string? pin)
    {
        if (SelectedDevice is not { CanConnect: true } device) return;
        IsBusy = true;
        statusIsDeviceHint = false;
        SetStatus(() => localizer["Status_Connecting"]);
        try
        {
            IPhoneLink link = device switch
            {
                UsbDeviceItem usb when adb is not null =>
                    await UsbPhoneLink.ConnectAsync(adb, usb.Device.Serial, Environment.MachineName, CancellationToken.None),
                WifiDeviceItem wifi => await ConnectWifiAsync(wifi.Target, pin),
                _ => throw new InvalidOperationException($"Cannot connect to {device.Key}"),
            };
            var connected = await PhoneController.CreateAsync(link, CancellationToken.None);
            controller = connected;
            IsPinNeeded = false;
            Pin = "";
            connected.FrameDecoded += frame =>
            {
                virtualCamera.Publish(frame);
                if (FrameReady is { } handler) handler(frame);
                else frame.Dispose();
            };
            connected.StreamFailed += error => Dispatcher.UIThread.Post(() => OnStreamFailed(connected, error));
            connected.ControlsReceived += state => Dispatcher.UIThread.Post(() =>
            {
                if (controller == connected) Controls.Apply(state);
            });
            connected.Disconnected += reason =>
            {
                Trace.TraceInformation($"Phone disconnected: {reason?.Message}");
                Dispatcher.UIThread.Post(() => _ = OnDisconnectedAsync(connected));
            };
            IsConnected = true;
            ToggleConnectionCommand.NotifyCanExecuteChanged();
            ForgetDeviceCommand.NotifyCanExecuteChanged();
            var phone = connected.Phone;
            var transport = TransportName(connected.Transport);
            TransportText = transport;
            SetStatus(() => localizer.Format("Status_Connected", phone.Manufacturer, phone.Model, transport));
            connected.AudioFailed += error => Dispatcher.UIThread.Post(() => OnAudioFailed(connected, error));
            BuildCameraList(connected.Capabilities);
            await StartStreamAsync();
            await ApplyAudioAsync();
        }
        catch (PhoneException e) when (e.Code == ErrorCodes.AppNotInstalled)
        {
            CanInstallPhoneApp = device is UsbDeviceItem && File.Exists(BundledApkPath);
            SetError(e);
        }
        catch (PhoneException e) when (e.Code is ErrorCodes.PinRequired or ErrorCodes.InvalidPin)
        {
            IsPinNeeded = true;
            Pin = "";
            SetError(e);
            PinRequested?.Invoke();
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

    /// <summary>Connects with the stored pairing (pinned certificate and token), or pairs with <paramref name="pin"/>.</summary>
    private async Task<IPhoneLink> ConnectWifiAsync(WifiTarget target, string? pin)
    {
        var pairing = settings.PairedPhones.FirstOrDefault(p => IsPairingOf(p, target));
        var credentials = new WifiCredentials(pairing?.Fingerprint, pairing?.Token, pin);
        WifiPhoneLink link;
        try
        {
            link = await WifiPhoneLink.ConnectAsync(target.Address, target.Port, Environment.MachineName, credentials, CancellationToken.None);
        }
        catch (PhoneException e) when (pairing is not null && e.Code == ErrorCodes.PinRequired)
        {
            // The phone forgot this PC; its certificate stays pinned while pairing again.
            SavePairing(pairing with { Token = null });
            throw;
        }
        catch (PhoneException e) when (pairing is not null && e.Code == ErrorCodes.CertificateChanged)
        {
            // Typing the PIN again is how the user accepts the new certificate.
            SavePairings(settings.PairedPhones.Where(p => p.PhoneId != pairing.PhoneId));
            throw;
        }
        var phone = link.Connection.Phone;
        if (phone.PhoneId is { } id && (phone.PairingToken ?? pairing?.Token) is { } token)
        {
            SavePairing(new PairedPhone(id, $"{phone.Manufacturer} {phone.Model}", link.Fingerprint, token, target.Address));
        }
        return link;
    }

    private void SavePairing(PairedPhone pairing) =>
        SavePairings(settings.PairedPhones.Where(p => p.PhoneId != pairing.PhoneId).Append(pairing));

    private void SavePairings(IEnumerable<PairedPhone> pairings)
    {
        settings = settings with { PairedPhones = pairings.ToList() };
        settingsStore.Save(settings);
    }

    private async Task DisconnectAsync()
    {
        var current = controller;
        if (current is null) return;
        controller = null;
        restartTimer.Stop();
        statsTimer.Stop();
        Controls.Detach();
        StopAudioDisplay();
        IsStreaming = false;
        IsConnected = false;
        ClearStats();
        updatingSelections = true;
        Cameras.Clear();
        Resolutions.Clear();
        FrameRates.Clear();
        updatingSelections = false;
        PreviewCleared?.Invoke();
        ToggleConnectionCommand.NotifyCanExecuteChanged();
        await current.DisposeAsync();
        RebuildDevices(force: false);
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
        Controls.Detach();
        ClearStats();
        PreviewCleared?.Invoke();
        SetError(error);
    }

    private async Task StartStreamAsync()
    {
        if (controller is not { } current || BuildRequest() is not { } request) return;
        statusIsDeviceHint = false;
        SetStatus(() => localizer["Status_Starting"]);
        var phone = current.Phone;
        controlsKey = AppSettings.ControlsKey(phone.PhoneId ?? $"{phone.Manufacturer} {phone.Model}", request.CameraId);
        request = request with { Controls = settings.Controls.GetValueOrDefault(controlsKey) };
        // Attached before the start: the phone sends the controls right after STREAM_STARTED.
        Controls.Attach(changes => current.SetControlsAsync(changes, CancellationToken.None));
        try
        {
            var effective = await current.StartAsync(request, CancellationToken.None);
            if (controller != current) return;
            IsStreaming = true;
            current.Statistics.TakeSnapshot();
            statsTimer.Start();
            SelectEffectiveFrameRate(effective.Fps);
            SetStatus(() => localizer.Format("Status_Streaming", effective.Width, effective.Height, effective.Fps, CodecItem.ShortName(effective.Codec)));
            StreamSummaryText = localizer.Format("Stream_Summary", effective.Width, effective.Height, effective.Fps, CodecItem.ShortName(effective.Codec));
            SaveSettings();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            IsStreaming = false;
            Controls.Detach();
            SetError(e);
        }
    }

    private async Task StopStreamAsync()
    {
        if (controller is not { } current) return;
        restartTimer.Stop();
        statsTimer.Stop();
        Controls.Detach();
        IsStreaming = false;
        ClearStats();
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
        StatReceived = localizer.Format("Stat_Fps", stats.ReceivedFps);
        StatDecoded = localizer.Format("Stat_Fps", stats.DecodedFps);
        StatBitrate = localizer.Format("Stat_Mbps", stats.MegabitsPerSecond);
        StatDecodeTime = localizer.Format("Stat_Ms", stats.AverageDecodeMs);
        StatDropped = localizer.Format("Stat_Count", stats.DroppedFrames);
    }

    private void ClearStats()
    {
        StatReceived = StatDecoded = StatBitrate = StatDecodeTime = StatDropped = "–";
    }

    private void SaveSettings()
    {
        if (updatingSelections) return;
        var transport = controller?.Transport ?? SelectedDevice?.Transport ?? PhoneTransport.Usb;
        settings = settings with
        {
            Language = Localizer.ToSettingValue(SelectedLanguage.Language),
            CameraId = SelectedCamera?.Camera.Id ?? settings.CameraId,
            Width = SelectedResolution?.Mode.Width ?? settings.Width,
            Height = SelectedResolution?.Mode.Height ?? settings.Height,
            Fps = SelectedFrameRate?.Fps ?? settings.Fps,
            UsbCodec = transport == PhoneTransport.Usb ? SelectedCodec.Codec : settings.UsbCodec,
            WifiCodec = transport == PhoneTransport.Wifi ? SelectedCodec.Codec : settings.WifiCodec,
            JpegQuality = JpegQuality,
            BitrateMbps = BitrateMbps,
            Rotation = Rotation,
            Mirror = Mirror,
            AudioEnabled = AudioEnabled,
            AudioDeviceId = audioDeviceSetting,
            NoiseSuppression = NoiseSuppression,
        };
        settingsStore.Save(settings);
    }

    partial void OnAudioEnabledChanged(bool value) => OnAudioSettingChanged();

    partial void OnSelectedAudioDeviceChanged(AudioDeviceItem? value)
    {
        // Only the user's choice is remembered; list rebuilds resolve the remembered choice again.
        if (!updatingSelections && value is not null) audioDeviceSetting = value.Device?.Id ?? AppSettings.SystemDefaultAudioDevice;
        OnAudioSettingChanged();
    }

    partial void OnNoiseSuppressionChanged(bool value) => OnAudioSettingChanged();

    private void OnAudioSettingChanged()
    {
        if (updatingSelections) return;
        SaveSettings();
        _ = ApplyAudioAsync();
    }

    /// <summary>Starts, restarts or stops the phone's audio to match the settings.</summary>
    private async Task ApplyAudioAsync()
    {
        await audioGate.WaitAsync();
        try
        {
            if (controller is not { } current) return;
            if (!AudioEnabled || !HasVirtualCable)
            {
                StopAudioDisplay();
                await current.StopAudioAsync(CancellationToken.None);
                return;
            }
            var device = SelectedAudioDevice;
            await current.StartAudioAsync(NoiseSuppression, device?.Device?.Id, CancellationToken.None);
            if (controller != current) return;
            IsAudioActive = true;
            SetAudioStatus(() => localizer.Format("Audio_Playing", device?.Display ?? localizer["Audio_DefaultDevice"]));
            levelTimer.Start();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            StopAudioDisplay();
            SetAudioStatus(() => DescribeAudioError(e));
        }
        finally
        {
            audioGate.Release();
        }
    }

    private void OnAudioFailed(PhoneController source, Exception error)
    {
        if (controller != source) return;
        StopAudioDisplay();
        SetAudioStatus(() => DescribeAudioError(error));
    }

    private string DescribeAudioError(Exception e) =>
        e is PhoneException ? DescribeError(e) : localizer.Format("Audio_PlaybackFailed", e.Message);

    private void StopAudioDisplay()
    {
        levelTimer.Stop();
        IsAudioActive = false;
        AudioLevel = 0;
        SetAudioStatus(() => "");
    }

    private void UpdateAudioLevel()
    {
        var peak = controller?.TakeAudioPeak() ?? 0;
        var level = peak <= 0 ? 0 : Math.Clamp((20 * Math.Log10(peak) + 60) / 60, 0, 1);
        // Fast attack, slow release, like a usual level meter.
        AudioLevel = Math.Max(level, AudioLevel * 0.75);
    }

    /// <summary>
    /// Lists the playback devices again; without <paramref name="force"/> nothing happens when they did not change.
    /// The microphone needs a virtual cable: without one the option turns off, and the cable is the output
    /// unless the user picked another one.
    /// </summary>
    private void LoadAudioDevices(bool force)
    {
        IReadOnlyList<AudioOutputDevice> outputs;
        try
        {
            outputs = AudioOutputs.List();
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Cannot list audio devices: {e.Message}");
            outputs = [];
        }
        var signature = string.Join('\n', outputs.Select(o => $"{o.Id}\t{o.Name}"));
        if (!force && signature == audioDevicesSignature) return;
        audioDevicesSignature = signature;

        var previousId = SelectedAudioDevice?.Device?.Id;
        var wasEnabled = AudioEnabled;
        var wasUpdating = updatingSelections;
        updatingSelections = true;
        try
        {
            AudioDevices.Clear();
            AudioDevices.Add(new AudioDeviceItem(null));
            foreach (var output in outputs.OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase)) AudioDevices.Add(new AudioDeviceItem(output));
            var cable = AudioDevices
                .Where(d => d.Device is not null && VirtualCables.IsVirtualCable(d.Device.Name))
                .OrderBy(d => VirtualCables.Rank(d.Device!.Name))
                .FirstOrDefault();
            HasVirtualCable = cable is not null;
            if (!HasVirtualCable) AudioEnabled = false;
            SelectedAudioDevice = audioDeviceSetting switch
            {
                AppSettings.SystemDefaultAudioDevice => AudioDevices[0],
                { } id when AudioDevices.FirstOrDefault(d => d.Device?.Id == id) is { } chosen => chosen,
                _ => cable ?? AudioDevices[0],
            };
        }
        finally
        {
            updatingSelections = wasUpdating;
        }
        // The output changed or the cable went away: restart or stop the audio to match.
        if (!wasUpdating && (previousId != SelectedAudioDevice?.Device?.Id || wasEnabled != AudioEnabled)) _ = ApplyAudioAsync();
    }

    /// <summary>Opens VB-CABLE's download page in the browser.</summary>
    [RelayCommand]
    private void OpenCableDownload()
    {
        try
        {
            Process.Start(new ProcessStartInfo(CableDownloadUrl) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Cannot open {CableDownloadUrl}: {e.Message}");
        }
    }

    private void SetAudioStatus(Func<string> text)
    {
        audioStatus = text;
        AudioStatusText = text();
    }

    private static string TransportName(PhoneTransport transport) => transport == PhoneTransport.Wifi ? "Wi-Fi" : "USB";

    private static bool TryParseAddress(string text, out IPAddress address) =>
        IPAddress.TryParse(text.Trim(), out address!) && address.AddressFamily == AddressFamily.InterNetwork;

    /// <summary>Remembers what the user chose for this phone and camera, for the next stream.</summary>
    private void SaveControls(CameraControls confirmed)
    {
        if (controlsKey is not { } key) return;
        var stored = settings.Controls.GetValueOrDefault(key) ?? new CameraControls();
        var updated = stored.With(confirmed);
        if (updated == stored) return;
        settings = settings with { Controls = new Dictionary<string, CameraControls>(settings.Controls) { [key] = updated } };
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
        Controls.RefreshTexts();
        foreach (var item in AudioDevices) item.Refresh();
        AudioStatusText = audioStatus();
        OnPropertyChanged(nameof(ConnectText));
        OnPropertyChanged(nameof(StreamText));
        OnPropertyChanged(nameof(QualityText));
        OnPropertyChanged(nameof(BitrateText));
        OnPropertyChanged(nameof(VirtualCameraText));
        StatusText = status();
        UpdateStats();
    }
}
