using OpenAcam.Core.Connection;
using OpenAcam.Core.Protocol;
using OpenAcam.Core.Video;
using OpenAcam.Media.Windows;

namespace OpenAcam.App.Streaming;

/// <summary>
/// One connected phone: its link (USB or WiFi), the stream and its decoding. Events are raised on background
/// threads; the view model marshals them to the UI thread.
/// </summary>
public sealed class PhoneController : IAsyncDisposable
{
    private readonly IPhoneLink link;
    private readonly VideoReceiver receiver;

    private PhoneController(IPhoneLink link, Capabilities capabilities)
    {
        this.link = link;
        Capabilities = capabilities;
        receiver = new VideoReceiver(CreateDecoder, () => _ = link.Connection.RequestKeyframeAsync(CancellationToken.None));
        receiver.FrameDecoded += frame =>
        {
            if (FrameDecoded is { } handler) handler(frame);
            else frame.Dispose();
        };
        var connection = link.Connection;
        connection.VideoConfigReceived += receiver.Configure;
        connection.FrameReceived += receiver.Enqueue;
        connection.ErrorReceived += error => StreamFailed?.Invoke(error);
        connection.ControlsReceived += state => ControlsReceived?.Invoke(state);
        connection.Disconnected += reason => Disconnected?.Invoke(reason);
    }

    public HelloAck Phone => link.Connection.Phone;

    public PhoneTransport Transport => link.Transport;

    public Capabilities Capabilities { get; }

    public StreamStatistics Statistics => receiver.Statistics;

    /// <summary>Raised on the decoding thread; the handler owns the frame and must dispose it.</summary>
    public event Action<Nv12Frame>? FrameDecoded;

    /// <summary>The phone reported a failure of the running stream.</summary>
    public event Action<PhoneException>? StreamFailed;

    /// <summary>The camera controls of the running stream, after each start and each change.</summary>
    public event Action<ControlsState>? ControlsReceived;

    public event Action<Exception?>? Disconnected;

    /// <summary>Reads the phone's cameras over a fresh link; the controller owns the link, also when this fails.</summary>
    public static async Task<PhoneController> CreateAsync(IPhoneLink link, CancellationToken cancellationToken)
    {
        try
        {
            var capabilities = await link.Connection.GetCapabilitiesAsync(cancellationToken);
            return new PhoneController(link, capabilities);
        }
        catch
        {
            await link.DisposeAsync();
            throw;
        }
    }

    /// <summary>Starts or reconfigures the stream; returns what the phone actually uses.</summary>
    public Task<StreamConfig> StartAsync(StreamConfig request, CancellationToken cancellationToken) =>
        link.Connection.StartStreamAsync(request, cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => link.Connection.StopStreamAsync(cancellationToken);

    public Task SetControlsAsync(CameraControls changes, CancellationToken cancellationToken) =>
        link.Connection.SetControlsAsync(changes, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await link.DisposeAsync();
        receiver.Dispose();
    }

    private static IVideoDecoder CreateDecoder(VideoConfig config)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            throw new PlatformNotSupportedException("Video decoding needs Windows 11");
        }
        return WindowsDecoders.Create(config);
    }
}
