using System.Security.Cryptography;

namespace US88.Core;

/// <summary>
/// Opcodes this project is allowed to send.
///
/// Only opcodes that were actually observed in captured L-Connect 3 traffic are
/// listed. Two opcodes are deliberately absent even though they are documented:
///
///   0x0B Reboot            -- changes device state
///   0x96 SwitchToDesktop   -- re-enumerates the panel as a Windows display,
///                             and we have not confirmed how to switch back
///
/// They are not defined here so they cannot be sent by accident. Anything not in
/// this enum was never observed in normal operation and must not be sent.
/// See docs/US88_PROTOCOL.md section 2.2.
/// </summary>
public enum Us88Opcode : byte
{
    /// <summary>Firmware version. Response[8..] is an ASCII string. Read-only, safe.</summary>
    GetVer = 0x0A,
    /// <summary>
    /// Backlight brightness, param[0] = 0..50 (see Us88Protocol.MaxBrightness).
    /// Observed values: 0, 37, 50.
    /// </summary>
    Brightness = 0x0E,
    /// <summary>
    /// Panel orientation. param[0] is a quarter-turn INDEX, not degrees:
    /// 0 = 0 deg, 1 = 90 deg, 2 = 180 deg, 3 = 270 deg.
    /// All four values were observed in captured vendor traffic.
    /// </summary>
    Rotate = 0x0D,
    /// <summary>Declare frame rate, param[0] = fps.</summary>
    FrameRate = 0x0F,
    /// <summary>
    /// Set device clock. param = BE u16 year, month, day, hour, minute, second,
    /// then a clock display mode byte (NOT the weekday -- see ClockParam).
    /// </summary>
    SyncClock = 0x33,
    /// <summary>Stop the on-panel clock display.</summary>
    StopClock = 0x34,
    /// <summary>Push a JPEG background frame. param = BE u32 payload length.</summary>
    PushJpg = 0x65,
    /// <summary>Push an RGBA PNG overlay layer. param = BE u32 payload length.</summary>
    PushPng = 0x66,
    /// <summary>Push an H.264 video block. param = BE u32 block length. Not used by us.</summary>
    StartPlay = 0x79,
    /// <summary>Poll device state. No payload. Used for flow control.</summary>
    QueryBlock = 0x7A,
    /// <summary>Stop playback.</summary>
    StopPlay = 0x7B,
}

/// <summary>
/// Wire format for the LIAN LI 8.8" Universal Screen panel (VID 1CBE, PID A088).
///
/// Every fact encoded here was verified against our own passive capture
/// (captures/us88/us88_USBPcap3.pcap, 2,104 commands). See docs/US88_PROTOCOL.md
/// section 2 for the evidence behind each constant.
/// </summary>
/// <summary>
/// Values seen in the last parameter byte of SyncClock (0x33).
///
/// This byte was initially misread as a weekday: the first capture happened on a
/// Tuesday and the byte read 2. A later capture, taken while the vendor software's
/// "offline clock" option was toggled, showed it changing between 2, 1 and 0 with
/// the date unchanged. See docs/US88_PROTOCOL.md 2.10.
/// </summary>
public enum Us88ClockMode : byte
{
    /// <summary>Offline clock disabled. Observed when the option was switched off.</summary>
    OfflineClockOff = 0,
    /// <summary>Offline clock enabled. Observed when the option was switched on.</summary>
    OfflineClockOn = 1,
    /// <summary>
    /// What the vendor software sends during normal image streaming. Whether this is
    /// a distinct third state is UNKNOWN, so it is only used as a neutral default.
    /// </summary>
    VendorStreaming = 2,
}

public static class Us88Protocol
{
    public const ushort VendorId = 0x1CBE;
    public const ushort ProductId = 0xA088;

    /// <summary>Bulk OUT endpoint. Verified from the captured ENDPOINT descriptor.</summary>
    public const byte EndpointOut = 0x01;
    /// <summary>Bulk IN endpoint. Verified from the captured ENDPOINT descriptor.</summary>
    public const byte EndpointIn = 0x81;

    /// <summary>Panel resolution, read from the IHDR/SOF of captured frames.</summary>
    public const int PanelWidth = 480;
    public const int PanelHeight = 1920;

    /// <summary>Every command is a fixed 512-byte frame.</summary>
    public const int HeaderLength = 512;
    /// <summary>Plaintext size before padding.</summary>
    public const int PlaintextLength = 500;
    /// <summary>500 bytes + PKCS7 -> 504 bytes of ciphertext.</summary>
    public const int CiphertextLength = 504;
    /// <summary>Every response is exactly 512 bytes, in plaintext.</summary>
    public const int ResponseLength = 512;

    /// <summary>
    /// DES key. The IV is the same 8 bytes. Confirmed by decrypting all 2,104
    /// captured headers: PKCS7 padding validates on every one.
    /// </summary>
    private static readonly byte[] DesKey = "slv3tuzx"u8.ToArray();

    /// <summary>Sentinel written outside the ciphertext, at header[510..512].</summary>
    private const byte Sentinel0 = 0xA1;
    private const byte Sentinel1 = 0x1A;

    /// <summary>Fixed bytes at plaintext[1..4]. Present in 2,104/2,104 captured headers.</summary>
    private const byte Fixed1 = 0x00;
    private const byte Fixed2 = 0x1A;
    private const byte Fixed3 = 0x6D;

    /// <summary>Response[1] is always this value. 2,104/2,104.</summary>
    public const byte ResponseMagic = 0xC8;

    /// <summary>
    /// Frame-rate ceiling we allow.
    ///
    /// The vendor software was never seen to declare more than 30 (values 30 and 24
    /// appeared), so 30 is what we permit. The MIT-licensed Linux implementation
    /// records the panel's own limit as max_fps 120, so the device would accept more;
    /// we stay at the observed figure because the capture pipeline saturates around
    /// 30 anyway and there is nothing to gain from exceeding what the vendor uses.
    /// </summary>
    public const int MaxFrameRate = 30;

    /// <summary>
    /// Maximum payload we will put in one bulk write.
    ///
    /// The largest transfer we actually captured was 202,752 payload bytes, and an
    /// earlier revision used that as the hard limit. That was too tight: it is just
    /// the biggest H.264 block the vendor happened to send during one capture, not a
    /// device limit, and a complex screen could legitimately produce a larger JPEG
    /// and get rejected mid-run. The Linux implementation records the panel's real
    /// limit as max_payload 512,000, which is what we use.
    /// </summary>
    public const int MaxPayload = 512_000;

    /// <summary>Largest single bulk write: payload plus the 512-byte header.</summary>
    public const int MaxTransfer = MaxPayload + HeaderLength;

    /// <summary>Largest payload actually seen in a capture. Kept for reference.</summary>
    public const int LargestObservedPayload = 202_752;

    /// <summary>
    /// Highest brightness value the vendor software was seen to send, and the
    /// panel's actual maximum.
    ///
    /// The captured values were 0x00 (0), 0x25 (37) and 0x32 (50), with 0x32 sent
    /// when the slider was pushed to maximum. That looked like an odd stopping point
    /// for a nominal 0-100 range until the panel was observed reaching full
    /// brightness at 50. So the range is 0-50, and anything above it would be a value
    /// the vendor software never sends.
    /// </summary>
    public const int MaxBrightness = 50;

    // The header timestamp must increase on every command; the device rejects
    // replays. Environment.TickCount64 supplies a wall-clock-rate millisecond
    // counter (the capture showed the vendor's timestamp advancing at exactly
    // 1.0000x wall clock), and _lastTimestamp guarantees strict monotonicity
    // even if two commands land in the same millisecond.
    private static uint _lastTimestamp;
    private static readonly object TimestampLock = new();

    private static uint NextTimestamp()
    {
        lock (TimestampLock)
        {
            var now = unchecked((uint)Environment.TickCount64);
            if (now <= _lastTimestamp) now = _lastTimestamp + 1;
            _lastTimestamp = now;
            return now;
        }
    }

    /// <summary>
    /// Build one 512-byte command header.
    /// </summary>
    /// <param name="opcode">Command opcode.</param>
    /// <param name="parameters">
    /// Bytes placed at plaintext[8..]. At most <see cref="PlaintextLength"/> - 8.
    /// </param>
    public static byte[] BuildHeader(Us88Opcode opcode, ReadOnlySpan<byte> parameters = default)
    {
        if (parameters.Length > PlaintextLength - 8)
            throw new ArgumentException("parameter block too large", nameof(parameters));

        var plain = new byte[PlaintextLength];
        plain[0] = (byte)opcode;
        plain[1] = Fixed1;
        plain[2] = Fixed2;
        plain[3] = Fixed3;

        // plaintext[4..8] = little-endian u32 millisecond timestamp
        var ts = NextTimestamp();
        plain[4] = (byte)(ts & 0xFF);
        plain[5] = (byte)((ts >> 8) & 0xFF);
        plain[6] = (byte)((ts >> 16) & 0xFF);
        plain[7] = (byte)((ts >> 24) & 0xFF);

        parameters.CopyTo(plain.AsSpan(8));

        using var des = DES.Create();
        des.Key = DesKey;
        des.IV = DesKey;              // key and IV are the same 8 bytes
        des.Mode = CipherMode.CBC;
        des.Padding = PaddingMode.PKCS7;
        using var enc = des.CreateEncryptor();
        var cipher = enc.TransformFinalBlock(plain, 0, plain.Length);
        if (cipher.Length != CiphertextLength)
            throw new InvalidOperationException(
                $"expected {CiphertextLength} ciphertext bytes, got {cipher.Length}");

        var header = new byte[HeaderLength];
        cipher.CopyTo(header, 0);
        // header[504..510] stays zero
        header[510] = Sentinel0;
        header[511] = Sentinel1;
        return header;
    }

    /// <summary>
    /// Parameter block for a payload-carrying command: a BIG-endian u32 length.
    /// Note the endianness differs from the timestamp, which is little-endian.
    /// Verified on 235/235 captured push commands.
    /// </summary>
    public static byte[] PayloadSizeParam(int length) =>
    [
        (byte)((length >> 24) & 0xFF),
        (byte)((length >> 16) & 0xFF),
        (byte)((length >> 8) & 0xFF),
        (byte)(length & 0xFF),
    ];

    /// <summary>
    /// Parameter block for <see cref="Us88Opcode.SyncClock"/>.
    ///
    /// The last byte is NOT the weekday. It looked like one at first because the
    /// capture happened on a Tuesday and the byte read 2, but a later capture of
    /// the vendor's clock option showed it changing between 2, 1 and 0 while the
    /// date stayed the same. It is a clock display mode. Its exact meaning is
    /// UNKNOWN, so the default reproduces the value the vendor software uses
    /// during normal image streaming.
    /// </summary>
    public static byte[] ClockParam(DateTime t, byte clockMode = DefaultClockMode) =>
    [
        (byte)((t.Year >> 8) & 0xFF),   // BE u16 year
        (byte)(t.Year & 0xFF),
        (byte)t.Month,
        (byte)t.Day,
        (byte)t.Hour,
        (byte)t.Minute,
        (byte)t.Second,
        clockMode,
    ];

    /// <summary>
    /// Clock mode byte the vendor software sends while streaming images. Observed
    /// values are 0, 1 and 2; 2 is what it uses in normal operation.
    /// </summary>
    public const byte DefaultClockMode = (byte)Us88ClockMode.VendorStreaming;

    /// <summary>Clock mode byte for an offline-clock preference.</summary>
    public static byte ClockModeFor(bool offlineClockEnabled) =>
        (byte)(offlineClockEnabled ? Us88ClockMode.OfflineClockOn
                                   : Us88ClockMode.OfflineClockOff);

    /// <summary>
    /// Parameter block for <see cref="Us88Opcode.Rotate"/>.
    ///
    /// The value is a bit field (bit 0 = rotate 90, bit 1 = flip 180), matching the
    /// reference implementation's `rotation &amp; 0x03`. Use
    /// <see cref="RotationPlan.For"/> to derive it rather than dividing an angle,
    /// because the host has to make up whatever the device does not apply to images.
    /// </summary>
    public static byte[] RotateParam(byte deviceValue) => [(byte)(deviceValue & 0x03)];

    /// <inheritdoc cref="RotateParam(byte)"/>
    public static byte[] RotateParam(PanelRotation rotation) =>
        RotateParam((byte)(((int)rotation / 90) & 0x03));

    /// <summary>
    /// A command frame: 512-byte header immediately followed by the payload, sent
    /// as ONE bulk write. The capture showed no chunking, up to 203,264 bytes.
    /// </summary>
    public static byte[] BuildFrame(Us88Opcode opcode, ReadOnlySpan<byte> payload)
    {
        var header = BuildHeader(opcode, PayloadSizeParam(payload.Length));
        var frame = new byte[HeaderLength + payload.Length];
        header.CopyTo(frame, 0);
        payload.CopyTo(frame.AsSpan(HeaderLength));
        return frame;
    }
}

/// <summary>Parsed 512-byte device response.</summary>
public readonly struct Us88Response(byte[] raw)
{
    public byte[] Raw { get; } = raw;

    /// <summary>The device echoes the opcode it just received. 2,104/2,104 in capture.</summary>
    public byte EchoedOpcode => Raw[0];

    /// <summary>Always 0xC8.</summary>
    public byte Magic => Raw[1];

    /// <summary>Device uptime in milliseconds, little-endian.</summary>
    public uint UptimeMs => (uint)(Raw[2] | (Raw[3] << 8) | (Raw[4] << 16) | (Raw[5] << 24));

    /// <summary>
    /// Number of queued blocks in the device. Never exceeded 4 in the capture.
    /// Not valid for <see cref="Us88Opcode.GetVer"/>, whose response carries the
    /// version string in this region instead.
    /// </summary>
    public byte BufferLevel => Raw[8];

    /// <summary>Version string, only meaningful for a GetVer response.</summary>
    public string VersionString =>
        System.Text.Encoding.ASCII.GetString(Raw, 8, 32).TrimEnd('\0', ' ');

    public bool LooksValid(Us88Opcode expected) =>
        Magic == Us88Protocol.ResponseMagic && EchoedOpcode == (byte)expected;
}
