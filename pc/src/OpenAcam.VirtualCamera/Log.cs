using System.Diagnostics;

namespace OpenAcam.VirtualCamera;

/// <summary>
/// Diagnostics for code running inside Windows services, where there is no console or debugger.
/// Writes to %ProgramData%\OpenAcam\logs\virtual-camera.log, only if the installer created that folder.
/// </summary>
internal static class Log
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly Lock Gate = new();
    private static readonly string? FilePath = ResolvePath();
    private static readonly string ProcessLabel = $"{Process.GetCurrentProcess().ProcessName}:{Environment.ProcessId}";

    public static void Write(string message)
    {
        if (FilePath is null) return;
        try
        {
            lock (Gate)
            {
                var file = new FileInfo(FilePath);
                if (file.Exists && file.Length > MaxBytes) file.Delete();
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{ProcessLabel}] {message}{Environment.NewLine}");
            }
        }
        catch (Exception)
        {
            // Logging must never break the camera.
        }
    }

    private static string? ResolvePath()
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OpenAcam", "logs");
        return Directory.Exists(directory) ? Path.Combine(directory, "virtual-camera.log") : null;
    }
}
