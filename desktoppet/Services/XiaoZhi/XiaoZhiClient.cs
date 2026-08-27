using DesktopPet.Audio;
using System.Buffers;

namespace DesktopPet.Services.XiaoZhi;

public sealed class XiaoZhiClient : IAsyncDisposable
{
    private readonly XiaoZhiConnection connection;
    private readonly ManagedOpusEncoder uploadEncoder = new(new AudioFormat(16000, 1, 60));

    public XiaoZhiClient(XiaoZhiConnection connection) => this.connection = connection;
    public XiaoZhiConnection Connection => connection;

    public async Task StartListeningAsync(CancellationToken cancellationToken)
    {
        if (connection.State == XiaoZhiConnectionState.Disconnected) await connection.ConnectAsync(cancellationToken).ConfigureAwait(false);
        await connection.SendListenAsync("start", "manual", cancellationToken).ConfigureAwait(false);
    }

    public Task StopListeningAsync(CancellationToken cancellationToken)
        => connection.SendListenAsync("stop", null, cancellationToken);

    public Task InterruptAsync(CancellationToken cancellationToken)
        => connection.SendAbortAsync("wake_word_detected", cancellationToken);

    public async Task SendPcmFrameAsync(ReadOnlyMemory<short> pcm, CancellationToken cancellationToken)
    {
        var packet = ArrayPool<byte>.Shared.Rent(4000);
        try
        {
            var length = uploadEncoder.Encode(pcm.Span, packet);
            await connection.SendAudioAsync(packet.AsMemory(0, length), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(packet);
        }
    }

    public async ValueTask DisposeAsync()
    {
        uploadEncoder.Dispose();
        await connection.DisposeAsync().ConfigureAwait(false);
    }
}
