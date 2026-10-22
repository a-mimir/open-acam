// Adapted from VCamNetSample by Simon Mourier (MIT): https://github.com/smourier/VCamNetSample
namespace OpenAcam.VirtualCamera.Hosting;

[GeneratedComClass]
public partial class ClassFactory : IClassFactory
{
    HRESULT IClassFactory.CreateInstance(nint pUnkOuter, in Guid riid, out nint ppvObject)
    {
        ppvObject = 0;
        if (pUnkOuter != 0) return Constants.CLASS_E_NOAGGREGATION;
        try
        {
            ppvObject = DirectN.Extensions.Com.ComObject.GetOrCreateComInstance(new Activator(), riid);
            return ppvObject == 0 ? Constants.E_NOINTERFACE : Constants.S_OK;
        }
        catch (Exception e)
        {
            Log.Write($"Cannot create the activator: {e}");
            return e.HResult;
        }
    }

    HRESULT IClassFactory.LockServer(BOOL fLock) => Constants.S_OK;
}
