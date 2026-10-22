using DirectN;
using DirectN.Extensions.Com;
using DirectN.Extensions.Utilities;
using Microsoft.Win32;
using OpenAcam.Shared;

namespace OpenAcam.Media.Windows.VirtualCamera;

public enum VirtualCameraError
{
    /// <summary>The media source DLL is not registered (run the installer).</summary>
    NotInstalled,
    /// <summary>Frame Server cannot read the DLL, usually because it lives in a private folder.</summary>
    AccessDenied,
    Failed,
}

public sealed class VirtualCameraException(VirtualCameraError error, string message) : Exception(message)
{
    public VirtualCameraError Error { get; } = error;
}

/// <summary>
/// Registers the "OpenACam" camera with Windows (MFCreateVirtualCamera) for as long as the app runs.
/// Camera apps then see it like any webcam; Frame Server loads the media source DLL to serve them.
/// </summary>
public sealed class VirtualCameraHost : IDisposable
{
    private IComObject<IMFVirtualCamera>? camera;

    private VirtualCameraHost(IComObject<IMFVirtualCamera> camera)
    {
        this.camera = camera;
    }

    /// <summary>Path of the registered media source DLL, or null when it is not installed.</summary>
    public static string? InstalledDllPath()
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"Software\Classes\CLSID\{{{VirtualCameraChannel.ActivatorClsid}}}\InprocServer32");
        return key?.GetValue(null) is string path && File.Exists(path) ? path : null;
    }

    /// <exception cref="VirtualCameraException">When the camera cannot be registered.</exception>
    public static VirtualCameraHost Register()
    {
        if (InstalledDllPath() is null)
        {
            throw new VirtualCameraException(VirtualCameraError.NotInstalled, "The virtual camera media source is not registered");
        }
        ComRuntime.EnsureMediaFoundationStarted();

        using var friendlyName = new Pwstr(VirtualCameraChannel.FriendlyName);
        using var sourceId = new Pwstr($"{{{VirtualCameraChannel.ActivatorClsid}}}");
        var hr = Functions.MFCreateVirtualCamera(
            MFVirtualCameraType.MFVirtualCameraType_SoftwareCameraSource,
            MFVirtualCameraLifetime.MFVirtualCameraLifetime_Session,
            MFVirtualCameraAccess.MFVirtualCameraAccess_CurrentUser,
            friendlyName,
            sourceId,
            0,
            0,
            out var created);
        ThrowOnError(hr, "MFCreateVirtualCamera");

        var camera = new ComObject<IMFVirtualCamera>(created);
        hr = camera.Object.Start(null!);
        if (hr.IsError)
        {
            camera.Dispose();
            ThrowOnError(hr, "IMFVirtualCamera.Start");
        }
        return new VirtualCameraHost(camera);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref camera, null) is not { } current) return;
        current.Object.Remove();
        current.Dispose();
    }

    private static void ThrowOnError(HRESULT hr, string call)
    {
        if (hr.IsSuccess) return;
        var error = hr == Constants.REGDB_E_CLASSNOTREG ? VirtualCameraError.NotInstalled
            : hr == Constants.E_ACCESSDENIED ? VirtualCameraError.AccessDenied
            : VirtualCameraError.Failed;
        throw new VirtualCameraException(error, $"{call} failed with {hr}");
    }
}
