namespace DesktopPet.Audio;

public interface IOpusEncoder : IDisposable
{
    AudioFormat Format { get; }
    int Encode(ReadOnlySpan<short> pcm, Span<byte> destination);
}

public interface IOpusDecoder : IDisposable
{
    int SampleRate { get; }
    int Channels { get; }
    int Decode(ReadOnlySpan<byte> packet, Span<short> destination, bool useForwardErrorCorrection = false);
}
