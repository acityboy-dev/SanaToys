namespace DesktopPet.Audio;

public readonly record struct AudioFormat(int SampleRate, int Channels, int FrameDurationMilliseconds)
{
    public int SamplesPerChannel => checked(SampleRate * FrameDurationMilliseconds / 1000);
    public int SamplesPerFrame => checked(SamplesPerChannel * Channels);

    public void Validate()
    {
        if (SampleRate is not (8000 or 12000 or 16000 or 24000 or 48000))
            throw new ArgumentOutOfRangeException(nameof(SampleRate), "Opus requires a supported sample rate.");
        if (Channels is < 1 or > 2) throw new ArgumentOutOfRangeException(nameof(Channels));
        if (FrameDurationMilliseconds is not (10 or 20 or 40 or 60))
            throw new ArgumentOutOfRangeException(nameof(FrameDurationMilliseconds));
    }
}
