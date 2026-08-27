using DesktopPet.Configuration;

namespace DesktopPet.Audio;

public static class AudioDevicePolicy
{
    public static void DemandCaptureAllowed(AudioConfig config)
    {
        if (!config.EnableCapture)
            throw new InvalidOperationException("Microphone capture is disabled in configuration.");
    }

    public static void DemandPlaybackAllowed(AudioConfig config)
    {
        if (!config.EnablePlayback || !config.AllowPhysicalOutputDevice)
            throw new InvalidOperationException("Physical audio playback is disabled in configuration.");
    }
}
