using DesktopPet.Audio;
using DesktopPet.Configuration;
using DesktopPet.Diagnostics;

namespace DesktopPet.Services.XiaoZhi;

public sealed class XiaoZhiAudioTransport : IDisposable
{
    private readonly XiaoZhiConnection connection;
    private readonly AudioConfig config;
    private readonly AudioLevelAnalyzer analyzer = new();
    private readonly PcmFrameQueue decodedQueue = new(8);
    private ManagedOpusDecoder? decoder;
    private WasapiPlaybackService? playback;
    private int decoderSampleRate;
    private int decoderChannels;
    private bool disposed;

    public XiaoZhiAudioTransport(XiaoZhiConnection connection, AudioConfig config)
    {
        this.connection = connection;
        this.config = config;
        connection.MessageReceived += OnMessage;
        connection.AudioPacketReceived += OnAudioPacket;
    }

    public float CurrentRms => analyzer.SmoothedRms;
    public ValueTask<short[]> ReadDecodedFrameAsync(CancellationToken cancellationToken) => decodedQueue.ReadAsync(cancellationToken);

    private void OnMessage(XiaoZhiServerMessage message)
    {
        if (message.Type == "hello" && message.AudioParameters is { } audio)
        {
            ConfigureDecoder(audio.SampleRate, audio.Channels);
            return;
        }
        if (message.Type != "tts") return;
        if (message.State == "start") StartPlayback();
        else if (message.State == "stop") StopPlayback();
    }

    private void ConfigureDecoder(int sampleRate, int channels)
    {
        if (decoder is not null && decoderSampleRate == sampleRate && decoderChannels == channels) return;
        decoder?.Dispose();
        decoder = new ManagedOpusDecoder(sampleRate, channels);
        decoderSampleRate = sampleRate;
        decoderChannels = channels;

    }

    private void StartPlayback()
    {
        if (!config.EnablePlayback || !config.AllowPhysicalOutputDevice || decoder is null) return;
        playback?.Dispose();
        playback = new WasapiPlaybackService(config);
        playback.Start(decoderSampleRate, decoderChannels);
    }

    public void StopPlayback()
    {
        playback?.Dispose();
        playback = null;
    }

    private void OnAudioPacket(ReadOnlyMemory<byte> packet)
    {
        try
        {
            var activeDecoder = decoder;
            if (activeDecoder is null)
            {
                ConfigureDecoder(24000, 1);
                activeDecoder = decoder!;
            }
            var pcm = new short[activeDecoder.SampleRate * activeDecoder.Channels * 120 / 1000];
            var samples = activeDecoder.Decode(packet.Span, pcm);
            if (samples <= 0) return;
            var frame = pcm.AsSpan(0, samples);
            analyzer.Analyze(frame);
            decodedQueue.TryWrite(frame);
            playback?.Enqueue(frame);
        }
        catch (Exception exception)
        {
            AppLog.Error("Invalid XiaoZhi Opus packet was ignored", exception);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        connection.MessageReceived -= OnMessage;
        connection.AudioPacketReceived -= OnAudioPacket;
        decodedQueue.Complete();
        StopPlayback();
        decoder?.Dispose();
    }
}
