using OpenAcam.Core.Adb;

namespace OpenAcam.Core.Tests;

public class AdbOutputParserTests
{
    [Fact]
    public void ParsesDevicesWithTheirStateAndModel()
    {
        const string output = """
            * daemon not running; starting now at tcp:5037
            * daemon started successfully
            List of devices attached
            FKTNW19C25002496       device product:STK-L03DV model:STK_LX3 device:HWSTK-HF transport_id:2
            emulator-5554          unauthorized transport_id:1
            R58M123                no permissions (user in plugdev group); see [http://developer.android.com/tools/device.html]

            """;

        var devices = AdbOutputParser.ParseDevices(output.Replace("\n", "\r\n"));

        Assert.Equal(3, devices.Count);
        Assert.Equal(new AdbDevice("FKTNW19C25002496", AdbDeviceState.Device, "STK LX3"), devices[0]);
        Assert.Equal(AdbDeviceState.Unauthorized, devices[1].State);
        Assert.Null(devices[1].Model);
        Assert.Equal(AdbDeviceState.NoPermissions, devices[2].State);
    }

    [Fact]
    public void ParsesAnEmptyDeviceList()
    {
        Assert.Empty(AdbOutputParser.ParseDevices("List of devices attached\r\n\r\n"));
    }

    [Theory]
    [InlineData("52345\r\n", 52345)]
    [InlineData("8080", 8080)]
    public void ParsesTheForwardedPort(string output, int expected)
    {
        Assert.Equal(expected, AdbOutputParser.ParseForwardPort(output));
    }

    [Fact]
    public void RejectsUnexpectedForwardOutput()
    {
        Assert.Throws<FormatException>(() => AdbOutputParser.ParseForwardPort("error: no devices/emulators found"));
    }

    [Theory]
    [InlineData("Performing Streamed Install\nadb: failed to install app.apk: Failure [INSTALL_FAILED_UPDATE_INCOMPATIBLE: Existing package dev.openacam signatures do not match newer version; ignoring!]",
        "INSTALL_FAILED_UPDATE_INCOMPATIBLE")]
    [InlineData("Failure [INSTALL_FAILED_USER_RESTRICTED]", "INSTALL_FAILED_USER_RESTRICTED")]
    [InlineData("Performing Streamed Install\nSuccess", null)]
    public void ReadsTheInstallFailureReason(string output, string? expected)
    {
        Assert.Equal(expected, AdbOutputParser.ParseInstallFailure(output));
    }
}
