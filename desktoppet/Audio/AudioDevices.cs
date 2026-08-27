using DesktopPet.Configuration;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace DesktopPet.Audio;

public sealed record AudioDeviceInfo(string Id, string Name, bool IsCapture);

public static class AudioDeviceCatalog
{
    public static IReadOnlyList<AudioDeviceInfo> Enumerate()
    {
        using var enumerator = new MMDeviceEnumerator();
        var result = new List<AudioDeviceInfo>();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            result.Add(new AudioDeviceInfo(device.ID, device.FriendlyName, true));
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            result.Add(new AudioDeviceInfo(device.ID, device.FriendlyName, false));
        return result;
    }
}

public sealed class WasapiPlaybackService : IDisposable
{
    private readonly AudioConfig config;
    private WasapiPlayer? output;
    private BufferedWaveProvider? buffer;

    public WasapiPlaybackService(AudioConfig config) => this.config = config;

    public void Start(int sampleRate, int channels)
    {
        AudioDevicePolicy.DemandPlaybackAllowed(config);
        if (output is not null) return;
        var format = new WaveFormat(sampleRate, 16, channels);
        buffer = new BufferedWaveProvider(format, TimeSpan.FromMilliseconds(Math.Clamp(config.JitterBufferMilliseconds, 60, 600)))
        {
            DiscardOnBufferOverflow = true,
            ReadFully = true
        };
        output = BuildPlayer();
        output.Init(buffer);
        output.Play();
    }

    private WasapiPlayer BuildPlayer()
    {
        var builder = new WasapiPlayerBuilder().WithSharedMode().WithLatency(50).WithEventSync();
        if (string.IsNullOrWhiteSpace(config.PlaybackDeviceId)) return builder.Build();
        using var enumerator = new MMDeviceEnumerator();
        return builder.WithDevice(enumerator.GetDevice(config.PlaybackDeviceId)).Build();
    }

    public void Enqueue(ReadOnlySpan<short> pcm)
    {
        if (buffer is null) return;
        var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(pcm);
        buffer.AddSamples(bytes);
    }

    public void Stop()
    {
        output?.Stop();
        output?.Dispose();
        output = null;
        buffer = null;
    }

    public void Dispose() => Stop();
}

public sealed class WasapiMicrophoneCapture : IDisposable
{
    private readonly AudioConfig config;
    private WasapiRecorder? capture;
    private CaptureDataAvailableHandler? captureHandler;

    public WasapiMicrophoneCapture(AudioConfig config) => this.config = config;
    public event Action<ReadOnlyMemory<byte>, WaveFormat>? DataAvailable;

    public void Start()
    {
        AudioDevicePolicy.DemandCaptureAllowed(config);
        if (capture is not null) return;
        var builder = new WasapiRecorderBuilder().WithSharedMode().WithEventSync().WithBufferLength(60)
            .WithFormat(new WaveFormat(16000, 16, 1));
        if (!string.IsNullOrWhiteSpace(config.CaptureDeviceId))
        {
            using var enumerator = new MMDeviceEnumerator();
            builder.WithDevice(enumerator.GetDevice(config.CaptureDeviceId));
        }
        capture = builder.Build();
        captureHandler = (buffer, _, _, _) =>
        {
            var owner = capture;
            if (owner is null || buffer.IsEmpty) return;
            DataAvailable?.Invoke(buffer.ToArray(), owner.WaveFormat);
        };
        capture.DataAvailable += captureHandler;
        capture.StartRecording();
    }

    public void Stop()
    {
        if (capture is null) return;
        if (captureHandler is not null) capture.DataAvailable -= captureHandler;
        capture.StopRecording();
        capture.Dispose();
        capture = null;
        captureHandler = null;
    }

    public void Dispose() => Stop();
}
