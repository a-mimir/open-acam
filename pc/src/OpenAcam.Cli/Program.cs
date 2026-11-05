using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Runtime.Versioning;
using OpenAcam.Cli;
using OpenAcam.Core.Adb;
using OpenAcam.Core.Connection;
using OpenAcam.Core.Discovery;
using OpenAcam.Core.Protocol;
using OpenAcam.Core.Video;
using OpenAcam.Media.Windows;
using OpenAcam.Media.Windows.Audio;
using OpenAcam.Media.Windows.VirtualCamera;

[assembly: SupportedOSPlatform("windows10.0.22000")]

// Developer tool: output is English and not localized (see CLAUDE.md).
const string Usage = """
    Usage:
      openacam-cli devices
      openacam-cli audio-devices
          Lists the playback devices usable with --audio-device.
      openacam-cli wifi-devices [IP...]
          Browses the local network (mDNS) for phones with WiFi connections allowed. Known phone
          addresses are also asked directly, which finds phones that ignore multicast while asleep.
      openacam-cli stream [--serial SERIAL | --wifi HOST [--pin PIN | --token TOKEN] [--fingerprint SHA256]]
                          [--camera ID] [--codec mjpeg|h264] [--size WxH] [--fps N] [--seconds N]
                          [--bitrate MBPS] [--quality 1-100] [--snapshot FILE.bmp] [--vcam]
          --wifi connects over TLS; the first time pass the PIN shown on the phone, later the printed
          token and fingerprint.
          --vcam also registers the "OpenACam" virtual camera and feeds it while streaming.
          --software-decode decodes H.264 on the CPU even when the GPU can do it.
          --controls JSON applies camera controls from the first frame, e.g. '{"zoom":2,"awbMode":"daylight"}'.
          --set JSON (repeatable) sends SET_CONTROLS every 2 s; with --snapshot, a frame is saved before each.
          --audio also records the phone microphone (--raw-audio: without noise suppression);
          --wav FILE.wav saves it; --play plays it on the default device, --audio-device ID on another one.
      openacam-cli vcam-snapshot [--size WxH] [--fps N] [--seconds N] [--snapshot FILE.bmp]
          Reads the "OpenACam" virtual camera like a camera app does and reports its frame rate.
    """;

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine(Usage);
    return 0;
}

using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};

try
{
    if (args[0] == "vcam-snapshot") return ReadVirtualCamera(Options.Parse(args.AsSpan(1)));
    if (args[0] == "wifi-devices") return await ListWifiDevicesAsync(args[1..], cancel.Token);
    if (args[0] == "audio-devices")
    {
        foreach (var output in AudioOutputs.List()) Console.WriteLine($"{output.Id}\t{output.Name}");
        return 0;
    }
    var options = args[0] == "stream" ? Options.Parse(args.AsSpan(1)) : null;
    if (options?.WifiHost is not null) return await StreamAsync(await ConnectWifiAsync(options, cancel.Token), options, cancel.Token);

    var adbPath = AdbLocator.Find();
    if (adbPath is null) return Fail("adb was not found. Install the Android platform-tools or set OPENACAM_ADB.");
    var adb = new AdbClient(adbPath);
    return args[0] switch
    {
        "devices" => await ListDevicesAsync(adb, cancel.Token),
        "stream" => await StreamAsync(await ConnectUsbAsync(adb, options!, cancel.Token), options!, cancel.Token),
        _ => Fail($"Unknown command '{args[0]}'.\n{Usage}"),
    };
}
catch (PhoneException e)
{
    return Fail($"{e.Code}: {e.Message}");
}
catch (ArgumentException e)
{
    return Fail(e.Message);
}
catch (VirtualCameraException e)
{
    return Fail($"Virtual camera {e.Error}: {e.Message}");
}
catch (OperationCanceledException)
{
    return 130;
}

static int ReadVirtualCamera(Options options)
{
    using var reader = VirtualCameraReader.Open(options.Width, options.Height, options.Fps);
    if (reader is null)
    {
        var names = string.Join(", ", VirtualCameraReader.ListCameraNames());
        return Fail($"No camera named \"OpenACam\" (found: {names}). Is the OpenACam app (or 'stream --vcam') running?");
    }
    Console.WriteLine($"Reading OpenACam at {reader.Width}x{reader.Height} @ {options.Fps} fps");

    Nv12Frame? last = null;
    int frames = 0;
    var started = Stopwatch.StartNew();
    var window = Stopwatch.StartNew();
    int windowFrames = 0;
    uint lastEmptyFlags = uint.MaxValue;
    while (started.Elapsed < TimeSpan.FromSeconds(options.Seconds))
    {
        var frame = reader.ReadFrame();
        if (frame is null)
        {
            if (reader.LastFlags != lastEmptyFlags) Console.WriteLine($"  read without a sample, flags 0x{reader.LastFlags:X}");
            lastEmptyFlags = reader.LastFlags;
            if ((reader.LastFlags & 0x3) != 0) break; // error or end of stream
            continue;
        }
        if (frames == 0) Console.WriteLine($"  first frame after {started.ElapsedMilliseconds} ms, {reader.LastSampleLength} bytes");
        last?.Dispose();
        last = frame;
        frames++;
        windowFrames++;
        if (window.Elapsed >= TimeSpan.FromSeconds(1))
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {windowFrames / window.Elapsed.TotalSeconds,5:F1} fps"));
            window.Restart();
            windowFrames = 0;
        }
    }
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Read {frames} frames in {started.Elapsed.TotalSeconds:F1} s"));
    if (options.SnapshotPath is { } path && last is not null)
    {
        BmpWriter.Write(path, last);
        Console.WriteLine($"Saved snapshot to {Path.GetFullPath(path)}");
    }
    last?.Dispose();
    return frames > 0 ? 0 : 1;
}

static async Task<int> ListDevicesAsync(AdbClient adb, CancellationToken cancellationToken)
{
    var devices = await adb.GetDevicesAsync(cancellationToken);
    if (devices.Count == 0) Console.WriteLine("No devices. Connect the phone by USB with USB debugging enabled.");
    foreach (var device in devices) Console.WriteLine($"{device.Serial}\t{device.State}\t{device.Model}");
    return 0;
}

static async Task<int> ListWifiDevicesAsync(string[] knownAddresses, CancellationToken cancellationToken)
{
    var known = knownAddresses.Select(a => IPAddress.TryParse(a, out var address) ? address : throw new ArgumentException($"Not an IP address: {a}"));
    var phones = await MdnsBrowser.BrowseAsync(known.ToList(), TimeSpan.FromSeconds(3), cancellationToken);
    if (phones.Count == 0) Console.WriteLine("No phones found. Turn on \"Allow WiFi connections\" in the phone app settings.");
    foreach (var phone in phones)
    {
        Console.WriteLine($"{phone.Address}:{phone.Port}\t{phone.Name}\tmodel={phone.Model}\tid={phone.PhoneId}\tproto={phone.ProtocolVersion}");
    }
    return 0;
}

static async Task<IPhoneLink> ConnectUsbAsync(AdbClient adb, Options options, CancellationToken cancellationToken)
{
    var devices = await adb.GetDevicesAsync(cancellationToken);
    var device = devices.FirstOrDefault(d => options.Serial is null ? d.State == AdbDeviceState.Device : d.Serial == options.Serial)
        ?? throw new ArgumentException("No authorized device found.");
    if (device.State != AdbDeviceState.Device) throw new ArgumentException($"{device.Serial} is {device.State}.");
    return await UsbPhoneLink.ConnectAsync(adb, device.Serial, "openacam-cli", cancellationToken);
}

static async Task<IPhoneLink> ConnectWifiAsync(Options options, CancellationToken cancellationToken)
{
    var host = options.WifiHost!;
    var port = ProtocolConstants.WifiPort;
    if (host.LastIndexOf(':') is var colon and > 0 && int.TryParse(host[(colon + 1)..], CultureInfo.InvariantCulture, out var parsed))
    {
        port = parsed;
        host = host[..colon];
    }
    var credentials = new WifiCredentials(options.Fingerprint, options.Token, options.Pin);
    var link = await WifiPhoneLink.ConnectAsync(host, port, "openacam-cli", credentials, cancellationToken);
    Console.WriteLine($"TLS certificate fingerprint: {link.Fingerprint}");
    if (link.Connection.Phone.PairingToken is { } token)
    {
        Console.WriteLine($"Paired. Next time use --token {token} --fingerprint {link.Fingerprint}");
    }
    return link;
}

static async Task<int> StreamAsync(IPhoneLink phoneLink, Options options, CancellationToken cancellationToken)
{
    await using var link = phoneLink;
    var connection = link.Connection;
    var phone = connection.Phone;
    Console.WriteLine($"Connected to {phone.Manufacturer} {phone.Model} over {link.Transport} (Android API {phone.AndroidSdk}, app {phone.AppVersion})");

    var capabilities = await connection.GetCapabilitiesAsync(cancellationToken);
    foreach (var camera in capabilities.Cameras)
    {
        var modes = string.Join(", ", camera.Modes.Select(m =>
            $"{m.Width}x{m.Height} mjpeg[{string.Join(',', m.Mjpeg ?? [])}] h264[{string.Join(',', m.H264 ?? [])}]"));
        Console.WriteLine($"  camera {camera.Id} ({camera.Facing}): {modes}");
    }

    using var feed = options.VirtualCamera ? new VirtualCameraFeed() : null;
    using var virtualCamera = options.VirtualCamera ? VirtualCameraHost.Register() : null;
    if (virtualCamera is not null) Console.WriteLine("Virtual camera \"OpenACam\" registered");
    if (feed is not null) feed.ConsumersChanged += () => Console.WriteLine($"  virtual camera consumers: {feed.ActiveConsumers}");

    using var receiver = new VideoReceiver(
        config =>
        {
            var decoder = WindowsDecoders.Create(config, preferHardware: !options.SoftwareDecode);
            Console.WriteLine($"Decoder: {WindowsDecoders.Describe(decoder)}");
            return decoder;
        },
        () => _ = connection.RequestKeyframeAsync(CancellationToken.None));
    Nv12Frame? lastFrame = null;
    var frameLock = new Lock();
    receiver.FrameDecoded += frame =>
    {
        feed?.Publish(frame);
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
    connection.ControlsReceived += state => Console.WriteLine($"Controls: {Encoding.UTF8.GetString(ProtocolJson.Serialize(state))}");

    var request = new StreamConfig(options.CameraId, options.Width, options.Height, options.Fps, options.Codec,
        options.JpegQuality, options.BitrateMbps * 1_000_000, Controls: ParseControls(options.Controls));
    var controlSets = options.ControlSets ?? [];
    var effective = await connection.StartStreamAsync(request, cancellationToken);
    Console.WriteLine($"Streaming {effective.Width}x{effective.Height} @ {effective.Fps} fps {effective.Codec} from camera {effective.CameraId}");

    WavWriter? wav = null;
    WasapiAudioPlayer? player = null;
    var audioLock = new Lock();
    int audioFrames = 0, audioPeak = 0;
    if (options.Audio)
    {
        connection.AudioFrameReceived += frame =>
        {
            var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(frame.Data.Span);
            var peak = 0;
            foreach (var sample in samples) peak = Math.Max(peak, Math.Abs((int)sample));
            lock (audioLock)
            {
                audioFrames++;
                audioPeak = Math.Max(audioPeak, peak);
                wav?.Write(frame.Data.Span);
                player?.Enqueue(frame.Data.Span);
            }
        };
        var audio = await connection.StartAudioAsync(new AudioRequest(options.NoiseSuppression), cancellationToken);
        Console.WriteLine($"Audio {audio.Codec} {audio.SampleRate} Hz x{audio.Channels}, noise suppression {audio.NoiseSuppression}");
        if (options.WavPath is { } wavPath) lock (audioLock) wav = new WavWriter(wavPath, audio.SampleRate, audio.Channels);
        if (options.Play)
        {
            var playing = new WasapiAudioPlayer(audio, options.AudioDevice);
            playing.Failed += e => Console.Error.WriteLine($"Playback failed: {e.Message}");
            lock (audioLock) player = playing;
        }
    }

    receiver.Statistics.TakeSnapshot();
    for (int second = 1; second <= options.Seconds; second++)
    {
        await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        if (second % 2 == 0 && second / 2 - 1 < controlSets.Count)
        {
            var index = second / 2 - 1;
            if (options.SnapshotPath is { } before)
            {
                var snapshot = Path.ChangeExtension(before, null) + $"-{index}.bmp";
                lock (frameLock) if (lastFrame is not null) BmpWriter.Write(snapshot, lastFrame);
                Console.WriteLine($"Saved {Path.GetFullPath(snapshot)}");
            }
            Console.WriteLine($"Set controls {controlSets[index]}");
            await connection.SetControlsAsync(ParseControls(controlSets[index])!, cancellationToken);
        }
        var stats = receiver.Statistics.TakeSnapshot();
        var audioText = "";
        if (options.Audio)
        {
            lock (audioLock)
            {
                var dbfs = audioPeak == 0 ? double.NegativeInfinity : 20 * Math.Log10(audioPeak / 32768.0);
                audioText = string.Create(CultureInfo.InvariantCulture, $"  audio {audioFrames,3} frames peak {dbfs,6:F1} dBFS");
                if (player is not null)
                {
                    audioText += string.Create(CultureInfo.InvariantCulture,
                        $"  queued {player.QueuedMilliseconds,3:F0}/{player.TargetMilliseconds,3:F0} ms underruns {player.Underruns}");
                }
                audioFrames = 0;
                audioPeak = 0;
            }
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"[{second,2}s] received {stats.ReceivedFps,5:F1} fps  decoded {stats.DecodedFps,5:F1} fps  " +
            $"{stats.MegabitsPerSecond,5:F1} Mbps  decode {stats.AverageDecodeMs,5:F2} ms  dropped {stats.DroppedFrames}{audioText}"));
    }
    if (options.Audio) await connection.StopAudioAsync(cancellationToken);
    await connection.StopStreamAsync(cancellationToken);
    lock (audioLock)
    {
        wav?.Dispose();
        wav = null;
        player?.Dispose();
        player = null;
    }
    if (options.WavPath is { } saved) Console.WriteLine($"Saved audio to {Path.GetFullPath(saved)}");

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

static CameraControls? ParseControls(string? json) =>
    json is null ? null : ProtocolJson.Deserialize<CameraControls>(Encoding.UTF8.GetBytes(json));

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}
