using OpenAcam.Core.Protocol;

namespace OpenAcam.Cli;

internal sealed record Options(
    string? Serial,
    string CameraId,
    VideoCodec Codec,
    int Width,
    int Height,
    int Fps,
    int Seconds,
    int BitrateMbps,
    int JpegQuality,
    string? SnapshotPath,
    bool VirtualCamera = false,
    string? WifiHost = null,
    string? Pin = null,
    string? Token = null,
    string? Fingerprint = null,
    string? Controls = null,
    IReadOnlyList<string>? ControlSets = null)
{
    public static Options Parse(ReadOnlySpan<string> args)
    {
        var options = new Options(null, "0", VideoCodec.Mjpeg, 1280, 720, 30, 5, 8, 85, null);
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--vcam")
            {
                options = options with { VirtualCamera = true };
                continue;
            }
            var value = i + 1 < args.Length ? args[i + 1] : throw new ArgumentException($"Missing value for {args[i]}");
            options = args[i] switch
            {
                "--serial" => options with { Serial = value },
                "--camera" => options with { CameraId = value },
                "--codec" => options with { Codec = value == "h264" ? VideoCodec.H264 : VideoCodec.Mjpeg },
                "--size" => WithSize(options, value),
                "--fps" => options with { Fps = int.Parse(value) },
                "--seconds" => options with { Seconds = int.Parse(value) },
                "--bitrate" => options with { BitrateMbps = int.Parse(value) },
                "--quality" => options with { JpegQuality = int.Parse(value) },
                "--snapshot" => options with { SnapshotPath = value },
                "--wifi" => options with { WifiHost = value },
                "--pin" => options with { Pin = value },
                "--token" => options with { Token = value },
                "--fingerprint" => options with { Fingerprint = value },
                "--controls" => options with { Controls = value },
                "--set" => options with { ControlSets = [.. options.ControlSets ?? [], value] },
                _ => throw new ArgumentException($"Unknown option {args[i]}"),
            };
            i++;
        }
        return options;
    }

    private static Options WithSize(Options options, string value)
    {
        var parts = value.Split('x');
        return options with { Width = int.Parse(parts[0]), Height = int.Parse(parts[1]) };
    }
}
