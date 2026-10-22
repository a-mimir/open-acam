using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenAcam.App.Localization;
using OpenAcam.Core.Protocol;

namespace OpenAcam.App.ViewModels;

/// <summary>
/// The camera controls of the running stream (docs/protocol.md "Camera controls"). User changes are coalesced
/// and sent as partial SET_CONTROLS; the phone's CONTROLS_STATE answers update the view once no change is in flight.
/// </summary>
public sealed partial class CameraControlsViewModel : ViewModelBase
{
    private static readonly TimeSpan SendDelay = TimeSpan.FromMilliseconds(60);
    private static readonly int[] StandardIso = [50, 64, 80, 100, 125, 160, 200, 250, 320, 400, 500, 640, 800, 1000, 1250, 1600, 2000, 2500, 3200, 4000, 5000, 6400];
    /// <summary>Shutter speeds as 1/x s, including 1/50, 1/100, 1/60 and 1/120 to match 50 and 60 Hz lighting.</summary>
    private static readonly int[] ShutterDenominators =
        [8000, 6400, 5000, 4000, 3200, 2500, 2000, 1600, 1250, 1000, 800, 640, 500, 400, 320, 250, 200, 160, 125, 120, 100, 80, 60, 50, 40, 30, 25, 20, 15];

    private readonly Localizer localizer = Localizer.Instance;
    private readonly DispatcherTimer sendTimer = new() { Interval = SendDelay };
    private Func<CameraControls, Task>? sender;
    private CameraControls pending = new();
    /// <summary>SET_CONTROLS sent and not answered yet; their answers would undo newer changes in the view.</summary>
    private int outstanding;
    /// <summary>True while phone values are copied into the properties, so they are not sent back.</summary>
    private bool applying;
    private MeasuredValues? measured;

    public CameraControlsViewModel()
    {
        Available = new AvailableControls();
        Zoom = 1;
        sendTimer.Tick += (_, _) => Flush();
    }

    /// <summary>Raised with the values the phone confirmed, limited to the controls this stream offers.</summary>
    public event Action<CameraControls>? Confirmed;

    public ObservableCollection<AwbItem> AwbModes { get; } = [];

    public ObservableCollection<AntibandingItem> AntibandingModes { get; } = [];

    public ObservableCollection<IsoItem> IsoValues { get; } = [];

    public ObservableCollection<ShutterItem> ShutterValues { get; } = [];

    /// <summary>True once the running stream reported its controls.</summary>
    [ObservableProperty]
    public partial bool IsAvailable { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(HasExposureCompensation), nameof(ExposureMin), nameof(ExposureMax), nameof(HasAeLock), nameof(HasManualExposure),
        nameof(HasWhiteBalance), nameof(HasAwbLock), nameof(HasManualFocus), nameof(FocusMax), nameof(HasZoom), nameof(ZoomMin),
        nameof(ZoomMax), nameof(HasTorch), nameof(HasAntibanding), nameof(HasStabilization), nameof(IsLimited))]
    public partial AvailableControls Available { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExposureText))]
    public partial int ExposureCompensation { get; set; }

    [ObservableProperty]
    public partial bool AeLock { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MeasuredText))]
    public partial bool ManualExposure { get; set; }

    [ObservableProperty]
    public partial IsoItem? SelectedIso { get; set; }

    [ObservableProperty]
    public partial ShutterItem? SelectedShutter { get; set; }

    [ObservableProperty]
    public partial AwbItem? SelectedAwb { get; set; }

    [ObservableProperty]
    public partial bool AwbLock { get; set; }

    [ObservableProperty]
    public partial bool ManualFocus { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FocusText))]
    public partial double FocusDistance { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomText))]
    public partial double Zoom { get; set; }

    [ObservableProperty]
    public partial bool Torch { get; set; }

    [ObservableProperty]
    public partial AntibandingItem? SelectedAntibanding { get; set; }

    [ObservableProperty]
    public partial bool Stabilization { get; set; }

    public bool HasExposureCompensation => Available.ExposureCompensation is not null;

    public int ExposureMin => Available.ExposureCompensation?.Min ?? 0;

    public int ExposureMax => Available.ExposureCompensation?.Max ?? 0;

    public bool HasAeLock => Available.AeLock;

    public bool HasManualExposure => Available.ManualExposure is not null;

    public bool HasWhiteBalance => Available.AwbModes is { Count: > 1 };

    public bool HasAwbLock => Available.AwbLock;

    public bool HasManualFocus => Available.FocusDistance is not null;

    public double FocusMax => Available.FocusDistance?.Max ?? 0;

    public bool HasZoom => Available.Zoom is { } zoom && zoom.Max > zoom.Min;

    public double ZoomMin => Available.Zoom?.Min ?? 1;

    public double ZoomMax => Available.Zoom?.Max ?? 1;

    public bool HasTorch => Available.Torch;

    public bool HasAntibanding => Available.AntibandingModes is { Count: > 1 };

    public bool HasStabilization => Available.Stabilization;

    /// <summary>High-speed streams (60 fps) only offer exposure compensation, the locks and zoom.</summary>
    public bool IsLimited => IsAvailable && !HasManualExposure && !HasWhiteBalance && !HasAntibanding && HasExposureCompensation;

    public string ExposureText =>
        localizer.Format("Controls_Exposure", ExposureCompensation * (Available.ExposureCompensation?.Step ?? 0));

    public string FocusText => FocusDistance < 0.05
        ? localizer.Format("Controls_Focus", localizer["Focus_Infinity"])
        : localizer.Format("Controls_Focus", 1 / FocusDistance < 1
            ? localizer.Format("Focus_Centimeters", Math.Round(100 / FocusDistance))
            : localizer.Format("Focus_Meters", 1 / FocusDistance));

    public string ZoomText => localizer.Format("Controls_Zoom", Zoom);

    public string MeasuredText => measured is { Iso: { } iso, ExposureTimeNs: { } time } && time > 0 && !ManualExposure
        ? localizer.Format("Controls_Measured", iso, Math.Round(1e9 / time))
        : "";

    /// <summary>Starts sending changes for a new stream; the controls appear when its state arrives.</summary>
    public void Attach(Func<CameraControls, Task> send)
    {
        sender = send;
        pending = new CameraControls();
        outstanding = 0;
        sendTimer.Stop();
        IsAvailable = false;
    }

    public void Detach()
    {
        sender = null;
        pending = new CameraControls();
        sendTimer.Stop();
        IsAvailable = false;
    }

    /// <summary>Takes a CONTROLS_STATE from the phone.</summary>
    public void Apply(ControlsState state)
    {
        if (sender is null) return;
        outstanding = Math.Max(0, outstanding - 1);
        applying = true;
        try
        {
            measured = state.Measured;
            if (!SameControls(state.Available, Available)) SetAvailable(state.Available);
            // Answers to older requests would move the controls the user is still adjusting.
            if (outstanding == 0 && pending.IsEmpty) SetValues(state.Values);
        }
        finally
        {
            applying = false;
        }
        IsAvailable = true;
        OnPropertyChanged(nameof(IsLimited));
        OnPropertyChanged(nameof(MeasuredText));
        Confirmed?.Invoke(Offered(state.Values, state.Available));
    }

    public void RefreshTexts()
    {
        foreach (var item in AwbModes) item.Refresh();
        foreach (var item in AntibandingModes) item.Refresh();
        foreach (var item in IsoValues) item.Refresh();
        foreach (var item in ShutterValues) item.Refresh();
        OnPropertyChanged(nameof(ExposureText));
        OnPropertyChanged(nameof(FocusText));
        OnPropertyChanged(nameof(ZoomText));
        OnPropertyChanged(nameof(MeasuredText));
    }

    [RelayCommand]
    private void Reset() => Queue(CameraControls.Defaults);

    partial void OnExposureCompensationChanged(int value) => Queue(new() { ExposureCompensation = value });

    partial void OnAeLockChanged(bool value) => Queue(new() { AeLock = value });

    partial void OnManualExposureChanged(bool value) =>
        // Without ISO and shutter the phone starts from what auto exposure measured.
        Queue(new() { ExposureMode = value ? ControlModes.Manual : ControlModes.Auto });

    partial void OnSelectedIsoChanged(IsoItem? value)
    {
        if (value is not null) Queue(new() { Iso = value.Iso });
    }

    partial void OnSelectedShutterChanged(ShutterItem? value)
    {
        if (value is not null) Queue(new() { ExposureTimeNs = value.ExposureTimeNs });
    }

    partial void OnSelectedAwbChanged(AwbItem? value)
    {
        if (value is not null) Queue(new() { AwbMode = value.Mode });
    }

    partial void OnAwbLockChanged(bool value) => Queue(new() { AwbLock = value });

    partial void OnManualFocusChanged(bool value) => Queue(new() { FocusMode = value ? ControlModes.Manual : ControlModes.Auto });

    partial void OnFocusDistanceChanged(double value)
    {
        if (ManualFocus) Queue(new() { FocusDistance = Math.Round(value, 2) });
    }

    partial void OnZoomChanged(double value) => Queue(new() { Zoom = Math.Round(value, 2) });

    partial void OnTorchChanged(bool value) => Queue(new() { Torch = value });

    partial void OnSelectedAntibandingChanged(AntibandingItem? value)
    {
        if (value is not null) Queue(new() { Antibanding = value.Mode });
    }

    partial void OnStabilizationChanged(bool value) => Queue(new() { Stabilization = value });

    private void Queue(CameraControls changes)
    {
        if (applying || sender is null) return;
        pending = pending.With(changes);
        if (!sendTimer.IsEnabled) sendTimer.Start();
    }

    private void Flush()
    {
        sendTimer.Stop();
        if (sender is not { } send || pending.IsEmpty) return;
        var changes = pending;
        pending = new CameraControls();
        outstanding++;
        _ = SendAsync(send, changes);
    }

    private async Task SendAsync(Func<CameraControls, Task> send, CameraControls changes)
    {
        try
        {
            await send(changes);
        }
        catch (Exception e)
        {
            outstanding = Math.Max(0, outstanding - 1);
            Trace.TraceWarning($"SET_CONTROLS failed: {e.Message}");
        }
    }

    private void SetAvailable(AvailableControls available)
    {
        Available = available;
        Replace(AwbModes, (available.AwbModes ?? []).Select(mode => new AwbItem(mode)));
        Replace(AntibandingModes, (available.AntibandingModes ?? []).Select(mode => new AntibandingItem(mode)));
        var exposure = available.ManualExposure;
        Replace(IsoValues, StandardIso.Where(iso => exposure is not null && iso >= exposure.IsoMin && iso <= exposure.IsoMax)
            .Select(iso => new IsoItem(iso)));
        Replace(ShutterValues, ShutterDenominators
            .Where(d => exposure is not null && 1e9 / d >= exposure.ExposureTimeMinNs && 1e9 / d <= exposure.ExposureTimeMaxNs)
            .Select(d => new ShutterItem(d)));
    }

    private void SetValues(CameraControls values)
    {
        ExposureCompensation = values.ExposureCompensation ?? 0;
        AeLock = values.AeLock ?? false;
        ManualExposure = values.ExposureMode == ControlModes.Manual;
        SelectedIso = values.Iso is { } iso ? IsoValues.MinBy(item => Math.Abs(item.Iso - iso)) : null;
        SelectedShutter = values.ExposureTimeNs is { } time ? ShutterValues.MinBy(item => Math.Abs(item.ExposureTimeNs - time)) : null;
        SelectedAwb = AwbModes.FirstOrDefault(item => item.Mode == values.AwbMode) ?? AwbModes.FirstOrDefault();
        AwbLock = values.AwbLock ?? false;
        ManualFocus = values.FocusMode == ControlModes.Manual;
        FocusDistance = values.FocusDistance ?? 0;
        Zoom = values.Zoom ?? 1;
        Torch = values.Torch ?? false;
        SelectedAntibanding = AntibandingModes.FirstOrDefault(item => item.Mode == values.Antibanding) ?? AntibandingModes.FirstOrDefault();
        Stabilization = values.Stabilization ?? false;
    }

    /// <summary>
    /// Only the controls this stream offers: a 60 fps stream resets white balance or focus to auto, and that
    /// must not replace what the user chose for 30 fps streams.
    /// </summary>
    private static CameraControls Offered(CameraControls values, AvailableControls available) => new()
    {
        ExposureCompensation = available.ExposureCompensation is null ? null : values.ExposureCompensation,
        AeLock = available.AeLock ? values.AeLock : null,
        ExposureMode = available.ManualExposure is null ? null : values.ExposureMode,
        Iso = available.ManualExposure is null ? null : values.Iso,
        ExposureTimeNs = available.ManualExposure is null ? null : values.ExposureTimeNs,
        AwbMode = available.AwbModes is { Count: > 0 } ? values.AwbMode : null,
        AwbLock = available.AwbLock ? values.AwbLock : null,
        FocusMode = available.FocusDistance is null ? null : values.FocusMode,
        FocusDistance = available.FocusDistance is null ? null : values.FocusDistance,
        Zoom = available.Zoom is null ? null : values.Zoom,
        Torch = available.Torch ? values.Torch : null,
        Antibanding = available.AntibandingModes is { Count: > 0 } ? values.Antibanding : null,
        Stabilization = available.Stabilization ? values.Stabilization : null,
    };

    /// <summary>Record equality compares the mode lists by reference; every state carries new lists.</summary>
    private static bool SameControls(AvailableControls a, AvailableControls b) =>
        a with { AwbModes = null, AntibandingModes = null } == b with { AwbModes = null, AntibandingModes = null }
        && (a.AwbModes ?? []).SequenceEqual(b.AwbModes ?? [])
        && (a.AntibandingModes ?? []).SequenceEqual(b.AntibandingModes ?? []);

    private static void Replace<T>(ObservableCollection<T> collection, IEnumerable<T> items)
    {
        collection.Clear();
        foreach (var item in items) collection.Add(item);
    }
}
