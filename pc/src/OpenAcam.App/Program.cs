using System.Runtime.Versioning;
using Avalonia;

[assembly: SupportedOSPlatform("windows10.0.22000")]

namespace OpenAcam.App;

internal static class Program
{
    // Don't use Avalonia or anything relying on a SynchronizationContext before AppMain is called.
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    // Also used by the visual designer.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();
}
