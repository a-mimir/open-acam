using DirectN;

namespace OpenAcam.Media.Windows;

internal static class ComRuntime
{
    [ThreadStatic]
    private static bool comInitialized;

    private static int mediaFoundationStarted;

    /// <summary>Joins the multithreaded apartment; WIC and Media Foundation objects are free-threaded.</summary>
    public static void EnsureComInitialized()
    {
        if (comInitialized) return;
        // S_FALSE (already initialized) and RPC_E_CHANGED_MODE (thread is already an STA) are both fine here.
        Functions.CoInitializeEx(0, (uint)COINIT.COINIT_MULTITHREADED);
        comInitialized = true;
    }

    public static void EnsureMediaFoundationStarted()
    {
        EnsureComInitialized();
        if (Interlocked.Exchange(ref mediaFoundationStarted, 1) == 0)
        {
            Functions.MFStartup(Constants.MF_VERSION, 0).ThrowOnError();
        }
    }
}
