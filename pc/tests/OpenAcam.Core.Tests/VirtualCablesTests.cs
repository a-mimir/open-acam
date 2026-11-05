using OpenAcam.Media.Windows.Audio;

namespace OpenAcam.Core.Tests;

public class VirtualCablesTests
{
    [Theory]
    [InlineData("CABLE Input (VB-Audio Virtual Cable)")]
    [InlineData("CABLE-A Input (VB-Audio Cable A)")]
    [InlineData("Voicemeeter Input (VB-Audio Voicemeeter VAIO)")]
    [InlineData("Line 1 (Virtual Audio Cable)")]
    [InlineData("OpenACam mic (VB-Audio Virtual Cable)")] // endpoint renamed by the user
    public void RecognizesCables(string name) => Assert.True(VirtualCables.IsVirtualCable(name));

    [Theory]
    [InlineData("Speakers (Realtek(R) Audio)")]
    [InlineData("Headphones (WH-1000XM4)")]
    [InlineData("Steam Streaming Speakers (Steam Streaming Speakers)")]
    [InlineData("LG HDR 4K (NVIDIA High Definition Audio)")]
    public void IgnoresRealDevices(string name) => Assert.False(VirtualCables.IsVirtualCable(name));

    [Fact]
    public void PrefersVbCableThenVoicemeetersMainInput()
    {
        int cable = VirtualCables.Rank("CABLE Input (VB-Audio Virtual Cable)");
        int main = VirtualCables.Rank("Voicemeeter Input (VB-Audio Voicemeeter VAIO)");
        int aux = VirtualCables.Rank("Voicemeeter AUX Input (VB-Audio Voicemeeter VAIO)");
        int numbered = VirtualCables.Rank("Voicemeeter In 1 (VB-Audio Voicemeeter VAIO)");

        Assert.True(cable < main);
        Assert.True(main < aux);
        Assert.True(main < numbered);
    }
}
