namespace OpenAcam.Media.Windows.Audio;

/// <summary>
/// Recognizes virtual audio cables among the playback devices. Windows has no virtual microphone without a
/// kernel driver, so the phone's sound is played into a cable and apps record from its other end
/// (VB-CABLE: play into "CABLE Input", record from "CABLE Output").
/// </summary>
/// <remarks>Self-contained (names only) so the tests can link it.</remarks>
public static class VirtualCables
{
    // Most preferred first. Endpoint names read "<endpoint> (<device>)"; the device part survives the user
    // renaming the endpoint in the Windows sound settings.
    private static readonly string[] Markers =
    [
        "VB-Audio Virtual Cable", // VB-CABLE
        "Voicemeeter Input (",    // Voicemeeter's main virtual input, not AUX, VAIO3 or the numbered ones
        "VB-Audio",               // VB-Audio's other cables (A+B, Hi-Fi) and Voicemeeter inputs
        "Voicemeeter",
        "Virtual Audio Cable",    // VAC
    ];

    /// <summary>How suitable a playback device is as the cable: 0 is the best, -1 means it is not a cable.</summary>
    public static int Rank(string deviceName) =>
        Array.FindIndex(Markers, marker => deviceName.Contains(marker, StringComparison.OrdinalIgnoreCase));

    public static bool IsVirtualCable(string deviceName) => Rank(deviceName) >= 0;
}
