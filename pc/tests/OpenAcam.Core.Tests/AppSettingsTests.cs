using System.Text.Json;
using OpenAcam.App.Settings;
using OpenAcam.Core.Protocol;

namespace OpenAcam.Core.Tests;

/// <summary>Settings files written by older versions must load with the current defaults for new fields.</summary>
public class AppSettingsTests
{
    [Fact]
    public void MissingFieldsKeepTheirDefaults()
    {
        const string olderFile = """{"language":"es","width":1920,"height":1080,"codec":"mjpeg"}""";

        var settings = JsonSerializer.Deserialize(olderFile, SettingsJsonContext.Default.AppSettings)!;

        Assert.Equal("es", settings.Language);
        Assert.Equal(1920, settings.Width);
        Assert.Equal(30, settings.Fps);
        Assert.Equal(VideoCodec.Mjpeg, settings.UsbCodec);
        Assert.Equal(VideoCodec.H264, settings.WifiCodec);
        Assert.NotNull(settings.PairedPhones);
        Assert.Empty(settings.PairedPhones);
        Assert.NotNull(settings.Controls);
        Assert.False(settings.AudioEnabled);
        Assert.True(settings.NoiseSuppression);
    }

    [Fact]
    public void PairedPhonesRoundTrip()
    {
        var phone = new PairedPhone("id-1", "HUAWEI STK-LX3", "6A81", "token", "192.168.1.8");
        var json = JsonSerializer.Serialize(new AppSettings { PairedPhones = [phone] }, SettingsJsonContext.Default.AppSettings);

        var read = JsonSerializer.Deserialize(json, SettingsJsonContext.Default.AppSettings)!;

        Assert.Equal(phone, Assert.Single(read.PairedPhones));
    }
}
