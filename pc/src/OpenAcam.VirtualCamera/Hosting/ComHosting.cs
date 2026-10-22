// Adapted from VCamNetSample by Simon Mourier (MIT): https://github.com/smourier/VCamNetSample
using System.ComponentModel;
using Microsoft.Win32;

namespace OpenAcam.VirtualCamera.Hosting;

/// <summary>The COM server exports of the NativeAOT DLL, used by regsvr32 and CoCreateInstance.</summary>
public static partial class ComHosting
{
    public static readonly Guid ActivatorClsid = new(VirtualCameraChannel.ActivatorClsid);

    private const string ClsidRegistryKey = @"Software\Classes\CLSID";

    /// <summary>Registers the activator in HKLM. Requires administrator rights.</summary>
    [UnmanagedCallersOnly(EntryPoint = nameof(DllRegisterServer))]
    public static uint DllRegisterServer() => WrapErrors(() =>
    {
        Log.Write($"Registering {DllPath}");
        using var serverKey = Registry.LocalMachine.CreateSubKey($@"{ClsidRegistryKey}\{ActivatorClsid:B}\InprocServer32");
        serverKey.SetValue(null, DllPath);
        serverKey.SetValue("ThreadingModel", "Both");
        return Constants.S_OK;
    });

    [UnmanagedCallersOnly(EntryPoint = nameof(DllUnregisterServer))]
    public static uint DllUnregisterServer() => WrapErrors(() =>
    {
        Log.Write($"Unregistering {DllPath}");
        using var key = Registry.LocalMachine.OpenSubKey(ClsidRegistryKey, writable: true);
        key?.DeleteSubKeyTree(ActivatorClsid.ToString("B"), throwOnMissingSubKey: false);
        return Constants.S_OK;
    });

    /// <summary>A NativeAOT runtime cannot be unloaded, so the DLL stays loaded.</summary>
    [UnmanagedCallersOnly(EntryPoint = nameof(DllCanUnloadNow))]
    public static uint DllCanUnloadNow() => (uint)Constants.S_FALSE;

    [UnmanagedCallersOnly(EntryPoint = nameof(DllGetClassObject))]
    public static unsafe uint DllGetClassObject(nint rclsid, nint riid, nint ppv) => WrapErrors(() =>
    {
        *(nint*)ppv = 0;
        var clsid = *(Guid*)rclsid;
        var iid = *(Guid*)riid;
        if (clsid != ActivatorClsid) return Constants.CLASS_E_CLASSNOTAVAILABLE;

        var unknown = DirectN.Extensions.Com.ComObject.GetOrCreateComInstance(new ClassFactory(), iid);
        *(nint*)ppv = unknown;
        return unknown == 0 ? Constants.E_NOINTERFACE : Constants.S_OK;
    });

    public static string DllPath { get; } = GetModulePath();

    private static uint WrapErrors(Func<HRESULT> action)
    {
        try
        {
            return (uint)action();
        }
        catch (UnauthorizedAccessException e)
        {
            Log.Write(e.ToString());
            return (uint)Constants.E_ACCESSDENIED;
        }
        catch (Exception e)
        {
            Log.Write(e.ToString());
            return (uint)e.HResult;
        }
    }

    /// <summary>Path of this native DLL (Assembly.Location is empty under NativeAOT).</summary>
    private static unsafe string GetModulePath()
    {
        const int GetModuleHandleExFlagFromAddress = 4;
        const int GetModuleHandleExFlagUnchangedRefCount = 2;
        delegate* unmanaged<uint> anyExport = &DllCanUnloadNow;
        if (!GetModuleHandleExW(GetModuleHandleExFlagFromAddress | GetModuleHandleExFlagUnchangedRefCount, (nint)anyExport, out var module))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        var name = stackalloc char[1024];
        var length = GetModuleFileNameW(module, name, 1024);
        if (length == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return new string(name, 0, (int)length);
    }

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetModuleHandleExW(uint flags, nint moduleName, out nint module);

    [LibraryImport("kernel32", SetLastError = true)]
    private static unsafe partial uint GetModuleFileNameW(nint module, char* fileName, uint size);
}
