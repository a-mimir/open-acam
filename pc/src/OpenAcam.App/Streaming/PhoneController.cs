using OpenAcam.Core.Adb;
using OpenAcam.Core.Connection;
using OpenAcam.Core.Protocol;
using OpenAcam.Core.Video;
using OpenAcam.Media.Windows;

namespace OpenAcam.App.Streaming;

/// <summary>
/// One connected phone: the USB link, the stream and its decoding. Events are raised on background
/// threads; the view model marshals them to the UI thread.
/// </summary>
public sealed class PhoneController : IAsyncDisposable
{
    private readonly UsbPhoneLink link;
    private readonly VideoReceiver receiver;

    private PhoneController(UsbPhoneLink link, Capabilities capabilities)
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
        connection.Disconnected += reason => Disconnected?.Invoke(reason);
    }

    public HelloAck Phone => link.Connection.Phone;

    public Capabilities Capabilities { get; }

    public StreamStatistics Statistics => receiver.Statistics;

    /// <summary>Raised on the decoding thread; the handler owns the frame and must dispose it.</summary>
    public event Action<Nv12Frame>? FrameDecoded;

    /// <summary>The phone reported a failure of the running stream.</summary>
    public event Action<PhoneException>? StreamFailed;

    public event Action<Exception?>? Disconnected;

    /// <exception cref="PhoneException">With a code from <see cref="ErrorCodes"/>.</exception>
    public static async Task<PhoneController> ConnectAsync(AdbClient adb, string serial, CancellationToken cancellationToken)
    {
        var link = await UsbPhoneLink.ConnectAsync(adb, serial, Environment.MachineName, cancellationToken);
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
