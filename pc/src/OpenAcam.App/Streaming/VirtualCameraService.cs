using OpenAcam.Core.Video;
using OpenAcam.Media.Windows.VirtualCamera;

namespace OpenAcam.App.Streaming;

public enum VirtualCameraState
{
    Starting,
    Ready,
    NotInstalled,
    AccessDenied,
    Failed,
}

/// <summary>
/// The "OpenACam" camera for as long as the app runs: its registration with Windows and the frame feed.
/// Without a phone, the media source shows its placeholder, so camera apps can keep it selected.
/// </summary>
public sealed class VirtualCameraService : IDisposable
{
    private readonly VirtualCameraFeed feed = new();
    private VirtualCameraHost? host;

    public VirtualCameraService()
    {
        feed.ConsumersChanged += () => StateChanged?.Invoke();
    }

    public VirtualCameraState State { get; private set; } = VirtualCameraState.Starting;

    /// <summary>Developer-facing reason when <see cref="State"/> is a failure.</summary>
    public string? Error { get; private set; }

    /// <summary>Number of camera apps reading the virtual camera right now.</summary>
    public int Consumers => feed.ActiveConsumers;

    /// <summary>Raised on a background thread.</summary>
    public event Action? StateChanged;

    public int Rotation
    {
        set => feed.Rotation = value;
    }

    public bool Mirror
    {
        set => feed.Mirror = value;
    }

    /// <summary>Registers the camera off the UI thread (Media Foundation calls can take a moment).</summary>
    public Task StartAsync() => Task.Run(() =>
    {
        try
        {
            host = VirtualCameraHost.Register();
            State = VirtualCameraState.Ready;
        }
        catch (VirtualCameraException e)
        {
            Error = e.Message;
            State = e.Error switch
            {
                VirtualCameraError.NotInstalled => VirtualCameraState.NotInstalled,
                VirtualCameraError.AccessDenied => VirtualCameraState.AccessDenied,
                _ => VirtualCameraState.Failed,
            };
        }
        catch (Exception e)
        {
            Error = e.Message;
            State = VirtualCameraState.Failed;
        }
        StateChanged?.Invoke();
    });

    /// <summary>Called on the decoding thread; does not take ownership of the frame.</summary>
    public void Publish(Nv12Frame frame)
    {
        if (State == VirtualCameraState.Ready) feed.Publish(frame);
    }

    public void Dispose()
    {
        host?.Dispose();
        feed.Dispose();
    }
}
