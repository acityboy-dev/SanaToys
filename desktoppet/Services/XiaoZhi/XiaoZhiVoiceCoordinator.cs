using System.Threading.Channels;
using System.Buffers;
using System.Runtime.InteropServices;
using DesktopPet.Audio;
using DesktopPet.Configuration;
using DesktopPet.Diagnostics;
using NAudio.Wave;

namespace DesktopPet.Services.XiaoZhi;

public sealed class XiaoZhiVoiceCoordinator : IAsyncDisposable
{
    private static readonly AudioFormat UploadFormat = new(16000, 1, 60);
    private readonly XiaoZhiConnection connection;
    private readonly AudioConfig config;
    private readonly ManagedOpusEncoder encoder = new(UploadFormat);
    private readonly WasapiMicrophoneCapture microphone;
    private readonly SemaphoreSlim lifecycleGate = new(1, 1);
    private Channel<byte[]>? captureFrames;
    private CancellationTokenSource? captureLifetime;
    private Task? captureWorker;
    private bool listening;
    private bool disposed;

    public XiaoZhiVoiceCoordinator(XiaoZhiConnection connection, AudioConfig config)
    {
        this.connection = connection;
        this.config = config;
        microphone = new WasapiMicrophoneCapture(config);
        microphone.DataAvailable += OnCaptureData;
    }

    public bool IsListening => listening;

    public async Task StartListeningAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (listening) return;
            if (connection.State is XiaoZhiConnectionState.Disconnected or XiaoZhiConnectionState.Error)
                await connection.ConnectAsync(cancellationToken).ConfigureAwait(false);
            await connection.SendListenAsync("start", "manual", cancellationToken).ConfigureAwait(false);
            connection.ReportLocalListening(true);
            listening = true;

            if (!config.EnableCapture) return;
            AudioDevicePolicy.DemandCaptureAllowed(config);
            captureFrames = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(8)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.DropOldest
            });
            captureLifetime = new CancellationTokenSource();
            captureWorker = ProcessCaptureAsync(captureFrames.Reader, captureLifetime.Token);
            microphone.Start();
        }
        catch
        {
            listening = false;
            connection.ReportLocalListening(false);
            throw;
        }
        finally
        {
            lifecycleGate.Release();
        }
    }

    public async Task StopListeningAsync(CancellationToken cancellationToken)
    {
        await lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!listening) return;
            microphone.Stop();
            var worker = captureWorker;
            captureFrames?.Writer.TryComplete();
            captureLifetime?.Cancel();
            if (worker is not null)
            {
                try { await worker.ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (Exception exception) { AppLog.Error("XiaoZhi microphone upload worker stopped", exception); }
            }
            captureWorker = null;
            captureFrames = null;
            captureLifetime?.Dispose();
            captureLifetime = null;
            await connection.SendListenAsync("stop", null, cancellationToken).ConfigureAwait(false);
            connection.ReportLocalListening(false);
            listening = false;
        }
        finally
        {
            lifecycleGate.Release();
        }
    }

    private void OnCaptureData(ReadOnlyMemory<byte> bytes, WaveFormat format)
    {
        if (format.SampleRate != UploadFormat.SampleRate || format.Channels != UploadFormat.Channels || format.BitsPerSample != 16)
        {
            AppLog.Info("A microphone buffer with an unexpected format was ignored.");
            return;
        }
        if (MemoryMarshal.TryGetArray(bytes, out var segment) && segment.Array is not null &&
            segment.Offset == 0 && segment.Count == segment.Array.Length)
            captureFrames?.Writer.TryWrite(segment.Array);
        else
            captureFrames?.Writer.TryWrite(bytes.ToArray());
    }

    private async Task ProcessCaptureAsync(ChannelReader<byte[]> reader, CancellationToken cancellationToken)
    {
        var assembler = new Pcm16FrameAssembler(UploadFormat.SamplesPerFrame);
        var completed = new List<ReadOnlyMemory<short>>(2);
        await foreach (var bytes in reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            completed.Clear();
            assembler.Push(bytes, completed.Add);
            foreach (var pcm in completed)
            {
                var packet = ArrayPool<byte>.Shared.Rent(4000);
                try
                {
                    var length = encoder.Encode(pcm.Span, packet);
                    await connection.SendAudioAsync(packet.AsMemory(0, length), cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(packet);
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        try { await StopListeningAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (Exception exception) { AppLog.Error("XiaoZhi voice shutdown failed", exception); }
        disposed = true;
        microphone.DataAvailable -= OnCaptureData;
        microphone.Dispose();
        encoder.Dispose();
        lifecycleGate.Dispose();
    }
}
