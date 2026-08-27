using Concentus;
using Concentus.Enums;

namespace DesktopPet.Audio;

public sealed class ManagedOpusEncoder : IOpusEncoder
{
    private readonly Concentus.IOpusEncoder encoder;

    public ManagedOpusEncoder(AudioFormat format)
    {
        format.Validate();
        Format = format;
        OpusCodecFactory.AttemptToUseNativeLibrary = false;
        encoder = OpusCodecFactory.CreateEncoder(format.SampleRate, format.Channels, OpusApplication.OPUS_APPLICATION_VOIP);
        encoder.Bitrate = format.SampleRate <= 16000 ? 24000 : 40000;
    }

    public AudioFormat Format { get; }

    public int Encode(ReadOnlySpan<short> pcm, Span<byte> destination)
    {
        if (pcm.Length != Format.SamplesPerFrame)
            throw new ArgumentException("PCM input must contain exactly one negotiated Opus frame.", nameof(pcm));
        return encoder.Encode(pcm, Format.SamplesPerChannel, destination, destination.Length);
    }

    public void Dispose() => encoder.Dispose();
}

public sealed class ManagedOpusDecoder : IOpusDecoder
{
    private readonly Concentus.IOpusDecoder decoder;

    public ManagedOpusDecoder(int sampleRate, int channels)
    {
        var format = new AudioFormat(sampleRate, channels, 20);
        format.Validate();
        SampleRate = sampleRate;
        Channels = channels;
        OpusCodecFactory.AttemptToUseNativeLibrary = false;
        decoder = OpusCodecFactory.CreateDecoder(sampleRate, channels);
    }

    public int SampleRate { get; }
    public int Channels { get; }

    public int Decode(ReadOnlySpan<byte> packet, Span<short> destination, bool useForwardErrorCorrection = false)
    {
        var maximumSamplesPerChannel = destination.Length / Channels;
        return decoder.Decode(packet, destination, maximumSamplesPerChannel, useForwardErrorCorrection) * Channels;
    }

    public void Dispose() => decoder.Dispose();
}
