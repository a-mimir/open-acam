namespace OpenAcam.Core.Adb;

/// <summary>Finds an adb executable: the one bundled with OpenACam first, then the Android SDK, then PATH.</summary>
public static class AdbLocator
{
    public static string? Find()
    {
        var executable = OperatingSystem.IsWindows() ? "adb.exe" : "adb";
        return Candidates(executable).FirstOrDefault(File.Exists);
    }

    private static IEnumerable<string> Candidates(string executable)
    {
        if (Environment.GetEnvironmentVariable("OPENACAM_ADB") is { Length: > 0 } explicitPath) yield return explicitPath;

        yield return Path.Combine(AppContext.BaseDirectory, "adb", executable);
        yield return Path.Combine(AppContext.BaseDirectory, executable);

        foreach (var variable in new[] { "ANDROID_HOME", "ANDROID_SDK_ROOT" })
        {
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } sdk)
            {
                yield return Path.Combine(sdk, "platform-tools", executable);
            }
        }

        if (OperatingSystem.IsWindows())
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            yield return Path.Combine(localAppData, "Android", "Sdk", "platform-tools", executable);
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            yield return Path.Combine(home, "Android", "Sdk", "platform-tools", executable);
        }

        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (directory.Length > 0) yield return Path.Combine(directory.Trim('"'), executable);
        }
    }
}
