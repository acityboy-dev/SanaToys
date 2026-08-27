using System.Threading.Channels;

namespace DesktopPet.Audio;

public sealed class PcmFrameQueue
{
    private readonly Channel<short[]> channel;

    public PcmFrameQueue(int capacity)
    {
        channel = Channel.CreateBounded<short[]>(new BoundedChannelOptions(Math.Max(2, capacity))
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });
    }

    public bool TryWrite(ReadOnlySpan<short> pcm) => channel.Writer.TryWrite(pcm.ToArray());
    public ValueTask<short[]> ReadAsync(CancellationToken cancellationToken) => channel.Reader.ReadAsync(cancellationToken);
    public void Complete(Exception? error = null) => channel.Writer.TryComplete(error);
}
