namespace DesktopPet.Audio;

public sealed class AudioLevelAnalyzer
{
    private float smoothedRms;
    public float SmoothedRms => smoothedRms;

    public float Analyze(ReadOnlySpan<short> pcm)
    {
        if (pcm.IsEmpty) return smoothedRms *= .9f;
        double sum = 0;
        for (var i = 0; i < pcm.Length; i++)
        {
            var sample = pcm[i] / 32768d;
            sum += sample * sample;
        }
        var rms = (float)Math.Sqrt(sum / pcm.Length);
        smoothedRms += (rms - smoothedRms) * (rms > smoothedRms ? .42f : .12f);
        return smoothedRms;
    }
}
