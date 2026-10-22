using System.Text;
using OpenAcam.Core.Protocol;

namespace OpenAcam.Core.Tests;

public class CameraControlsTests
{
    /// <summary>Sent by the reference phone for camera 0 at 1280x720, 30 fps.</summary>
    private const string PhoneState = """
        {"available":{"exposureCompensation":{"min":-4,"max":4,"step":0.5},"aeLock":true,
        "manualExposure":{"isoMin":50,"isoMax":3200,"exposureTimeMinNs":100000,"exposureTimeMaxNs":33333333},
        "awbModes":["auto","incandescent","fluorescent","daylight","cloudy-daylight"],"awbLock":true,
        "focusDistance":{"max":14},"zoom":{"min":1,"max":6},"torch":true,"antibandingModes":["auto","50hz","60hz"],
        "stabilization":true},
        "values":{"exposureCompensation":0,"aeLock":false,"exposureMode":"manual","iso":3200,"exposureTimeNs":30000000,
        "awbMode":"auto","awbLock":false,"focusMode":"auto","zoom":1,"torch":false,"antibanding":"auto","stabilization":false},
        "measured":{"iso":4000,"exposureTimeNs":30000000,"focusDistance":1.8338221311569214}}
        """;

    [Fact]
    public void ReadsThePhoneState()
    {
        var state = ProtocolJson.Deserialize<ControlsState>(Encoding.UTF8.GetBytes(PhoneState));

        Assert.Equal(new ExposureCompensationRange(-4, 4, 0.5), state.Available.ExposureCompensation);
        Assert.Equal(new ManualExposureRange(50, 3200, 100_000, 33_333_333), state.Available.ManualExposure);
        Assert.Equal(["auto", "50hz", "60hz"], state.Available.AntibandingModes!);
        Assert.Equal(14, state.Available.FocusDistance!.Max);
        Assert.True(state.Available.Torch);
        Assert.Equal(ControlModes.Manual, state.Values.ExposureMode);
        Assert.Equal(30_000_000, state.Values.ExposureTimeNs);
        Assert.Equal(4000, state.Measured!.Iso);
    }

    [Fact]
    public void ChangesOnlyCarryTheFieldsSet()
    {
        var json = Encoding.UTF8.GetString(ProtocolJson.Serialize(new CameraControls { Zoom = 2, Torch = true }));

        Assert.Equal("""{"zoom":2,"torch":true}""", json);
    }

    [Fact]
    public void LaterChangesWin()
    {
        var merged = new CameraControls { Zoom = 2, AwbMode = "daylight" }.With(new CameraControls { Zoom = 3, Torch = true });

        Assert.Equal(new CameraControls { Zoom = 3, AwbMode = "daylight", Torch = true }, merged);
        Assert.True(new CameraControls().IsEmpty);
        Assert.False(merged.IsEmpty);
    }

    [Fact]
    public void StreamRequestsCarryStoredControls()
    {
        var request = new StreamConfig("0", 1280, 720, 30, VideoCodec.Mjpeg, Controls: new CameraControls { AwbLock = true });

        var json = Encoding.UTF8.GetString(ProtocolJson.Serialize(request));

        Assert.Contains("\"controls\":{\"awbLock\":true}", json);
    }
}
