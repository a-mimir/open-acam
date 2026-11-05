namespace OpenAcam.Core.Adb;

public enum AdbDeviceState
{
    Device,
    Unauthorized,
    Offline,
    NoPermissions,
    Other,
}

public sealed record AdbDevice(string Serial, AdbDeviceState State, string? Model)
{
    public string DisplayName => Model is null ? Serial : $"{Model} ({Serial})";
}

public static class AdbOutputParser
{
    /// <summary>Parses the output of <c>adb devices -l</c>.</summary>
    public static IReadOnlyList<AdbDevice> ParseDevices(string output)
    {
        var devices = new List<AdbDevice>();
        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.Ordinal) || line.StartsWith('*'))
            {
                continue;
            }
            var parts = line.Split(' ', '\t', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;

            string? model = null;
            foreach (var part in parts.Skip(2))
            {
                if (part.StartsWith("model:", StringComparison.Ordinal)) model = part["model:".Length..].Replace('_', ' ');
            }
            devices.Add(new AdbDevice(parts[0], ParseState(parts[1]), model));
        }
        return devices;
    }

    /// <summary>Parses the local port printed by <c>adb forward tcp:0 ...</c>.</summary>
    public static int ParseForwardPort(string output)
    {
        if (int.TryParse(output.Trim(), out var port) && port is > 0 and <= 65535) return port;
        throw new FormatException($"Unexpected adb forward output: '{output.Trim()}'");
    }

    private static AdbDeviceState ParseState(string state) => state switch
    {
        "device" => AdbDeviceState.Device,
        "unauthorized" => AdbDeviceState.Unauthorized,
        "offline" => AdbDeviceState.Offline,
        "no" => AdbDeviceState.NoPermissions, // "no permissions"
        _ => AdbDeviceState.Other,
    };

    /// <summary>The reason in "Failure [INSTALL_FAILED_...: details]" from adb install, or null.</summary>
    public static string? ParseInstallFailure(string output)
    {
        var start = output.IndexOf("Failure [", StringComparison.Ordinal);
        if (start < 0) return null;
        start += "Failure [".Length;
        var end = output.IndexOfAny([':', ']', ' '], start);
        return end < 0 ? output[start..].Trim() : output[start..end];
    }
}
