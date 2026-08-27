using System.Buffers.Binary;

namespace DesktopPet.Audio;

public sealed class Pcm16FrameAssembler
{
    private readonly short[] frame;
    private int count;
    private byte pendingLowByte;
    private bool hasPendingLowByte;

    public Pcm16FrameAssembler(int samplesPerFrame)
    {
        if (samplesPerFrame <= 0) throw new ArgumentOutOfRangeException(nameof(samplesPerFrame));
        frame = new short[samplesPerFrame];
    }

    public void Push(ReadOnlySpan<byte> littleEndianPcm16, Action<ReadOnlyMemory<short>> onFrame)
    {
        ArgumentNullException.ThrowIfNull(onFrame);
        var offset = 0;
        if (hasPendingLowByte && !littleEndianPcm16.IsEmpty)
        {
            frame[count++] = unchecked((short)(pendingLowByte | littleEndianPcm16[0] << 8));
            hasPendingLowByte = false;
            offset = 1;
            EmitIfFull(onFrame);
        }

        while (offset + 1 < littleEndianPcm16.Length)
        {
            frame[count++] = BinaryPrimitives.ReadInt16LittleEndian(littleEndianPcm16.Slice(offset, 2));
            offset += 2;
            EmitIfFull(onFrame);
        }

        if (offset < littleEndianPcm16.Length)
        {
            pendingLowByte = littleEndianPcm16[offset];
            hasPendingLowByte = true;
        }
    }

    public void Reset()
    {
        count = 0;
        hasPendingLowByte = false;
    }

    private void EmitIfFull(Action<ReadOnlyMemory<short>> onFrame)
    {
        if (count != frame.Length) return;
        onFrame(frame.ToArray());
        count = 0;
    }
}
