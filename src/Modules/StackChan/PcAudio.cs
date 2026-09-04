using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using Concentus;
using Concentus.Enums;
using NAudio.Wave;

namespace SanaToys.StackChan;

/// <summary>
/// 기기 대신 PC가 맡는 오디오 끝단. 서버 음성(Opus)을 PC 스피커로 재생하고,
/// 타이핑한 글은 Windows 음성 합성으로 읽어 16 kHz Opus로 인코딩해 기기(→서버)에 마이크 입력처럼 보냅니다.
/// PC 마이크를 직접 보내는 것도 지원합니다.
/// </summary>
public sealed class PcAudio : IDisposable
{
    public const int InSampleRate = 16000, InFrameMs = 60, InFrameSamples = InSampleRate * InFrameMs / 1000;

    private readonly SpeechSynthesizer synth = new();
    private readonly IOpusEncoder encoder = OpusCodecFactory.CreateEncoder(InSampleRate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
    private IOpusDecoder? decoder;
    private int decoderRate;
    private WaveOutEvent? player;
    private BufferedWaveProvider? playback;
    private WaveInEvent? mic;
    private readonly List<short> micPending = [];
    private readonly object gate = new();

    /// <summary>인코딩된 Opus 프레임(16 kHz / 60 ms) 한 개. 기기로 전송하면 됩니다.</summary>
    public event Action<byte[]>? OpusIn;
    public IReadOnlyList<string> Voices { get; }
    public string CurrentVoice => synth.Voice.Name;
    public bool MicOpen => mic is not null;

    public PcAudio()
    {
        encoder.Bitrate = 24000;
        Voices = synth.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo.Name).ToList();
        var korean = synth.GetInstalledVoices().FirstOrDefault(v => v.Enabled && v.VoiceInfo.Culture.TwoLetterISOLanguageName == "ko");
        if (korean is not null) synth.SelectVoice(korean.VoiceInfo.Name);
    }

    public void SelectVoice(string name) { if (Voices.Contains(name)) synth.SelectVoice(name); }

    /* ------------------------------- 스피커 (서버 → PC) ------------------------------- */
    public void Play(int sampleRate, int frameMs, byte[] opus)
    {
        lock (gate)
        {
            if (decoder is null || decoderRate != sampleRate)
            {
                decoder = OpusCodecFactory.CreateDecoder(sampleRate, 1); decoderRate = sampleRate;
                player?.Dispose();
                playback = new BufferedWaveProvider(new WaveFormat(sampleRate, 16, 1)) { BufferDuration = TimeSpan.FromSeconds(4), DiscardOnBufferOverflow = true };
                player = new WaveOutEvent { DesiredLatency = 120 };
                player.Init(playback); player.Play();
            }
            int samples = sampleRate * frameMs / 1000;
            var pcm = new short[samples];
            int decoded = decoder.Decode(opus, pcm, samples, false);
            if (decoded <= 0) return;
            var bytes = new byte[decoded * 2];
            Buffer.BlockCopy(pcm, 0, bytes, 0, bytes.Length);
            playback!.AddSamples(bytes, 0, bytes.Length);
        }
    }

    public void FlushPlayback() { lock (gate) playback?.ClearBuffer(); }

    /* ------------------------------ 타이핑 → 음성 → Opus ------------------------------ */
    /// <summary>글을 16 kHz PCM으로 합성한 뒤 60 ms Opus 프레임으로 잘라 실시간 간격으로 OpusIn을 발생시킵니다.</summary>
    public async Task SpeakToDevice(string text, CancellationToken token)
    {
        using var stream = new MemoryStream();
        lock (gate)
        {
            synth.SetOutputToAudioStream(stream, new SpeechAudioFormatInfo(InSampleRate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            synth.Speak(text);
            synth.SetOutputToNull();
        }
        var pcm = new short[stream.Length / 2];
        Buffer.BlockCopy(stream.GetBuffer(), 0, pcm, 0, pcm.Length * 2);
        // 앞뒤 300 ms 무음: 서버 VAD가 문장 시작·끝을 인식하도록
        var padded = new short[InSampleRate * 3 / 10 + pcm.Length + InSampleRate * 3 / 10];
        Array.Copy(pcm, 0, padded, InSampleRate * 3 / 10, pcm.Length);
        await SendPcm(padded, realtime: true, token);
    }

    private async Task SendPcm(short[] pcm, bool realtime, CancellationToken token)
    {
        var frame = new short[InFrameSamples];
        var opus = new byte[1275];
        for (int offset = 0; offset < pcm.Length && !token.IsCancellationRequested; offset += InFrameSamples)
        {
            Array.Clear(frame);
            Array.Copy(pcm, offset, frame, 0, Math.Min(InFrameSamples, pcm.Length - offset));
            int len; lock (gate) len = encoder.Encode(frame, InFrameSamples, opus, opus.Length);
            if (len > 0) OpusIn?.Invoke(opus[..len]);
            if (realtime) await Task.Delay(InFrameMs - 5, token);
        }
    }

    /* ---------------------------------- PC 마이크 ---------------------------------- */
    public void StartMic()
    {
        if (mic is not null) return;
        mic = new WaveInEvent { WaveFormat = new WaveFormat(InSampleRate, 16, 1), BufferMilliseconds = 20 };
        mic.DataAvailable += (_, e) =>
        {
            var samples = new short[e.BytesRecorded / 2];
            Buffer.BlockCopy(e.Buffer, 0, samples, 0, e.BytesRecorded);
            List<short[]> ready = [];
            lock (micPending)
            {
                micPending.AddRange(samples);
                while (micPending.Count >= InFrameSamples) { ready.Add(micPending.GetRange(0, InFrameSamples).ToArray()); micPending.RemoveRange(0, InFrameSamples); }
            }
            var opus = new byte[1275];
            foreach (var frame in ready)
            {
                int len; lock (gate) len = encoder.Encode(frame, InFrameSamples, opus, opus.Length);
                if (len > 0) OpusIn?.Invoke(opus[..len]);
            }
        };
        mic.StartRecording();
    }

    public void StopMic() { mic?.StopRecording(); mic?.Dispose(); mic = null; lock (micPending) micPending.Clear(); }

    public void Dispose()
    {
        StopMic();
        lock (gate) { player?.Dispose(); player = null; }
        synth.Dispose();
    }
}
