namespace US88.Core.Led;

/// <summary>A colour for one LED. Byte order on the wire is R, G, B.</summary>
public readonly record struct LedColor(byte R, byte G, byte B)
{
    public static readonly LedColor Black = new(0, 0, 0);

    public static LedColor FromBgra(byte b, byte g, byte r) => new(r, g, b);

    /// <summary>Scale all channels by 0..1, for brightness and breathing.</summary>
    public LedColor Scale(double factor)
    {
        factor = Math.Clamp(factor, 0, 1);
        return new LedColor((byte)(R * factor), (byte)(G * factor), (byte)(B * factor));
    }

    /// <summary>HSV with h in [0,360), s and v in [0,1]. Used by the rainbow effects.</summary>
    public static LedColor FromHsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        double c = v * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = v - c;
        (double r, double g, double b) = (h / 60) switch
        {
            < 1 => (c, x, 0.0),
            < 2 => (x, c, 0.0),
            < 3 => (0.0, c, x),
            < 4 => (0.0, x, c),
            < 5 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return new LedColor((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }
}

/// <summary>
/// The LED ring around the panel: a SEPARATE USB device (VID 0416, PID 8050) from
/// the screen itself, with its own WinUSB handle.
///
/// Protocol, from our capture and confirmed against the MIT Linux implementation:
///
///     64-byte plaintext packet, no encryption at all (unlike the panel)
///       [0]      0x11   set-LEDs command
///       [1]      LED offset: 0, 20, 40
///       [2..4]   padding
///       [4..64]  20 LEDs x 3 bytes, R G B
///
///     60 LEDs total, so three packets make one frame. There is no commit command:
///     each packet takes effect as it arrives.
///
/// The effects the vendor software offers are not firmware features -- the host
/// computes every frame and streams it at about 30 fps. Our capture shows 85-89
/// writes per second, which is three packets per frame at ~29.5 fps.
/// </summary>
public sealed class LedRing : IDisposable
{
    public const ushort VendorId = 0x0416;
    public const ushort ProductId = 0x8050;

    /// <summary>Same endpoint addresses as the panel, but a 64-byte max packet.</summary>
    public const byte EndpointOut = 0x01;
    public const byte EndpointIn = 0x81;

    public const int PacketSize = 64;
    public const int LedsPerPacket = 20;
    public const int LedCount = 60;
    private const byte CmdSetLeds = 0x11;
    private const int ColorOffset = 4;

    /// <summary>Frame rate the vendor software streams at, from the capture.</summary>
    public const int VendorFps = 30;

    private readonly WinUsbDevice _device = new(EndpointOut, EndpointIn);
    private readonly byte[] _packet = new byte[PacketSize];

    public bool IsOpen => _device.IsOpen;
    public string DevicePath => _device.DevicePath;
    public long PacketsSent { get; private set; }

    /// <summary>
    /// Set by the caller once a write has failed, so teardown does not try to send a
    /// farewell frame down a pipe that is not accepting writes.
    ///
    /// It matters during a reconnect storm: that send cannot succeed and costs a full
    /// pipe timeout, so it roughly doubles how long each failed cycle takes while
    /// adding traffic to a device that is already refusing it.
    /// </summary>
    public bool Faulted { get; set; }

    public static List<string> Discover() => WinUsbDevice.FindPaths(VendorId, ProductId);

    public void Open(int timeoutMs = 1000)
    {
        var paths = Discover();
        if (paths.Count == 0)
            throw new InvalidOperationException(
                $"LED 링을 찾을 수 없습니다 (VID_{VendorId:X4}&PID_{ProductId:X4}).");
        _device.Open(paths[0], timeoutMs);
    }

    /// <summary>
    /// Send one full frame: three packets covering LEDs 0-19, 20-39 and 40-59.
    ///
    /// Shorter spans are padded with black rather than left alone, so a partial
    /// buffer cannot leave stale colours lit on part of the ring.
    /// </summary>
    public void SetFrame(ReadOnlySpan<LedColor> colors)
    {
        for (int chunk = 0; chunk * LedsPerPacket < LedCount; chunk++)
        {
            Array.Clear(_packet);
            _packet[0] = CmdSetLeds;
            _packet[1] = (byte)(chunk * LedsPerPacket);

            for (int i = 0; i < LedsPerPacket; i++)
            {
                int led = chunk * LedsPerPacket + i;
                var c = led < colors.Length ? colors[led] : LedColor.Black;
                int at = ColorOffset + i * 3;
                _packet[at] = c.R;
                _packet[at + 1] = c.G;
                _packet[at + 2] = c.B;
            }

            _device.Write(_packet, PacketSize);
            PacketsSent++;
        }
    }

    /// <summary>Turn the ring off by sending black. There is no dedicated off command.</summary>
    public void Clear() => SetFrame(stackalloc LedColor[LedCount]);

    public void Dispose()
    {
        // Best effort: leave the ring dark rather than frozen on the last frame, but
        // never let a failing write stop teardown -- and do not attempt it at all on a
        // pipe that has already refused a write.
        try
        {
            if (_device.IsOpen && !Faulted) Clear();
        }
        catch (Exception)
        {
        }
        _device.Dispose();
    }
}
