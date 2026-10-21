using System.Globalization;
using System.Runtime.Versioning;
using OpenAcam.Cli;
using OpenAcam.Core.Adb;
using OpenAcam.Core.Connection;
using OpenAcam.Core.Protocol;
using OpenAcam.Core.Video;
using OpenAcam.Media.Windows;

[assembly: SupportedOSPlatform("windows10.0.22000")]

// Developer tool: output is English and not localized (see CLAUDE.md).
const string Usage = """
    Usage:
      openacam-cli devices
      openacam-cli stream [--serial SERIAL] [--camera ID] [--codec mjpeg|h264] [--size WxH] [--fps N]
                          [--seconds N] [--bitrate MBPS] [--quality 1-100] [--snapshot FILE.bmp]
    """;

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine(Usage);
    return 0;
}

var adbPath = AdbLocator.Find();
if (adbPath is null)
{
    Console.Error.WriteLine("adb was not found. Install the Android platform-tools or set OPENACAM_ADB.");
    return 1;
}
var adb = new AdbClient(adbPath);
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};

try
{
    return args[0] switch
    {
        "devices" => await ListDevicesAsync(adb, cancel.Token),
        "stream" => await StreamAsync(adb, Options.Parse(args.AsSpan(1)), cancel.Token),
        _ => Fail($"Unknown command '{args[0]}'.\n{Usage}"),
    };
}
catch (PhoneException e)
{
    return Fail($"{e.Code}: {e.Message}");
}
catch (OperationCanceledException)
{
    return 130;
}

static async Task<int> ListDevicesAsync(AdbClient adb, CancellationToken cancellationToken)
{
    var devices = await adb.GetDevicesAsync(cancellationToken);
    if (devices.Count == 0) Console.WriteLine("No devices. Connect the phone by USB with USB debugging enabled.");
    foreach (var device in devices) Console.WriteLine($"{device.Serial}\t{device.State}\t{device.Model}");
    return 0;
}

static async Task<int> StreamAsync(AdbClient adb, Options options, CancellationToken cancellationToken)
{
    var devices = await adb.GetDevicesAsync(cancellationToken);
    var device = devices.FirstOrDefault(d => options.Serial is null ? d.State == AdbDeviceState.Device : d.Serial == options.Serial);
    if (device is null) return Fail("No authorized device found.");
    if (device.State != AdbDeviceState.Device) return Fail($"{device.Serial} is {device.State}.");

    await using var link = await UsbPhoneLink.ConnectAsync(adb, device.Serial, "openacam-cli", cancellationToken);
    var connection = link.Connection;
    var phone = connection.Phone;
    Console.WriteLine($"Connected to {phone.Manufacturer} {phone.Model} (Android API {phone.AndroidSdk}, app {phone.AppVersion})");

    var capabilities = await connection.GetCapabilitiesAsync(cancellationToken);
    foreach (var camera in capabilities.Cameras)
    {
        var modes = string.Join(", ", camera.Modes.Select(m =>
            $"{m.Width}x{m.Height} mjpeg[{string.Join(',', m.Mjpeg ?? [])}] h264[{string.Join(',', m.H264 ?? [])}]"));
        Console.WriteLine($"  camera {camera.Id} ({camera.Facing}): {modes}");
    }

    using var receiver = new VideoReceiver(
        WindowsDecoders.Create,
        () => _ = connection.RequestKeyframeAsync(CancellationToken.None));
    Nv12Frame? lastFrame = null;
    var frameLock = new Lock();
    receiver.FrameDecoded += frame =>
    {
        lock (frameLock)
        {
            lastFrame?.Dispose();
            lastFrame = frame;
        }
    };
    receiver.DecoderFailed += e => Console.Error.WriteLine($"Decoder failed: {e.Message}");
    connection.VideoConfigReceived += receiver.Configure;
    connection.FrameReceived += receiver.Enqueue;
    connection.ErrorReceived += e => Console.Error.WriteLine($"Phone error {e.Code}: {e.Message}");

    var request = new StreamConfig(options.CameraId, options.Width, options.Height, options.Fps, options.Codec,
        options.JpegQuality, options.BitrateMbps * 1_000_000);
    var effective = await connection.StartStreamAsync(request, cancellationToken);
    Console.WriteLine($"Streaming {effective.Width}x{effective.Height} @ {effective.Fps} fps {effective.Codec} from camera {effective.CameraId}");

    receiver.Statistics.TakeSnapshot();
    for (int second = 1; second <= options.Seconds; second++)
    {
        await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        var stats = receiver.Statistics.TakeSnapshot();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"[{second,2}s] received {stats.ReceivedFps,5:F1} fps  decoded {stats.DecodedFps,5:F1} fps  " +
            $"{stats.MegabitsPerSecond,5:F1} Mbps  decode {stats.AverageDecodeMs,5:F2} ms  dropped {stats.DroppedFrames}"));
    }
    await connection.StopStreamAsync(cancellationToken);

    if (options.SnapshotPath is { } path)
    {
        lock (frameLock)
        {
            if (lastFrame is null) return Fail("No frame was decoded.");
            BmpWriter.Write(path, lastFrame);
            Console.WriteLine($"Saved {lastFrame.Width}x{lastFrame.Height} snapshot to {Path.GetFullPath(path)}");
        }
    }
    lock (frameLock) lastFrame?.Dispose();
    return 0;
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}
