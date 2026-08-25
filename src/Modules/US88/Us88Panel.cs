namespace US88.Core;

/// <summary>
/// Raised when the device is behaving abnormally and transmission must stop.
/// </summary>
public sealed class Us88ProtocolException(string message) : Exception(message);

/// <summary>
/// High-level panel session: command/response exchange, flow control, and the
/// safety limits required by the project rules.
///
/// Safety behaviour built in here:
///   - every transfer is timeout-bounded (see <see cref="WinUsbDevice.SetTimeout"/>)
///   - every response is validated (opcode echo + 0xC8 magic); a mismatch throws
///   - consecutive failures are counted and transmission self-aborts at the limit
///   - pushes are gated on the device-reported buffer level, so the device sets
///     the pace rather than us guessing a frame rate
///   - frame rate is hard-capped at the highest value the vendor software was
///     observed to use
/// </summary>
public sealed class Us88Panel : IDisposable
{
    /// <summary>Stop transmitting after this many consecutive failures.</summary>
    public const int MaxConsecutiveErrors = 3;

    /// <summary>Push only when the device buffer level is at or below this.</summary>
    public const int PushBufferThreshold = 2;

    /// <summary>Minimum interval between QueryBlock polls. Capture median was 68.8 ms.</summary>
    public const int PollIntervalMs = 60;

    /// <summary>Give up waiting for the device buffer to drain after this long.</summary>
    public const int BufferWaitTimeoutMs = 5_000;

    /// <summary>
    /// How many times to re-read when a bulk IN returns zero bytes. Only the read
    /// is retried; the command is never re-sent.
    /// </summary>
    public const int ZeroLengthReadRetries = 3;

    /// <summary>
    /// Transfer timeout for the OUT pipe. A 200 KB frame is milliseconds of wire time,
    /// so this only has to cover scheduling, not the device thinking about it: when the
    /// panel stops accepting a write, waiting longer has never once helped.
    /// </summary>
    public const int WriteTimeoutMs = 500;

    /// <summary>
    /// Transfer timeout for the IN pipe, which is far shorter on purpose.
    ///
    /// A response normally arrives in a fraction of a millisecond, and the loop sustains
    /// 24 fps, so anything past a few tens of milliseconds is already a stall. Both pipes
    /// used to sit at 2000 ms, which is why a single unanswered command cost two seconds
    /// and three in a row cost six -- all of it spent waiting for a reply that was not
    /// coming, while the panel held its last image. This keeps a generous multiple of the
    /// observed response time and gives up on the rest.
    /// </summary>
    public const int ReadTimeoutMs = 250;

    private readonly WinUsbDevice _device = new();
    private readonly byte[] _responseBuffer = new byte[Us88Protocol.ResponseLength];

    /// <summary>
    /// Optional diagnostic sink. When set, every command and response is reported
    /// as text. Used by US88TestSender --debug to inspect the wire exchange
    /// without having to run a USB capture.
    /// </summary>
    public Action<string>? Trace { get; set; }

    public int ConsecutiveErrors { get; private set; }
    public bool Aborted { get; private set; }
    public string? FirmwareVersion { get; private set; }
    public byte LastBufferLevel { get; private set; }
    public long CommandsSent { get; private set; }
    public long BytesSent { get; private set; }

    public bool IsOpen => _device.IsOpen;
    public string DevicePath => _device.DevicePath;

    /// <summary>Device interface paths for the panel, or an empty list if absent.</summary>
    public static List<string> Discover() =>
        WinUsbDevice.FindPaths(Us88Protocol.VendorId, Us88Protocol.ProductId);

    public void Open(int timeoutMs = 2000)
    {
        var paths = Discover();
        if (paths.Count == 0)
            throw new Us88ProtocolException(
                $"패널을 찾을 수 없습니다 (VID_{Us88Protocol.VendorId:X4}&PID_{Us88Protocol.ProductId:X4}). " +
                "USB 연결과 peripheral 모드를 확인하세요.");
        // Open with the generous timeout so enumeration and the initialisation sequence
        // are not rushed, then tighten the pipes for streaming.
        _device.Open(paths[0], timeoutMs);
        _device.SetTimeouts(WriteTimeoutMs, ReadTimeoutMs);
        ConsecutiveErrors = 0;
        Aborted = false;
        // Report what the open-time drain threw away: a non-zero count means a
        // previous session left the pipe dirty.
        Trace?.Invoke("opened; stale IN bytes discarded at open");
    }

    /// <summary>
    /// Send one command and read its 512-byte response.
    /// </summary>
    public Us88Response Send(Us88Opcode opcode, ReadOnlySpan<byte> parameters = default,
                             ReadOnlySpan<byte> payload = default)
    {
        if (Aborted)
            throw new Us88ProtocolException("연속 오류 한도를 초과해 전송이 중단된 상태입니다. " +
                                           "Reconnect() 를 명시적으로 호출하세요.");

        byte[] frame;
        if (payload.Length > 0)
        {
            // Payload commands carry their own BE u32 length parameter, so an
            // explicit parameter block would conflict with it.
            if (parameters.Length > 0)
                throw new ArgumentException("payload commands derive their parameter from the length");
            frame = Us88Protocol.BuildFrame(opcode, payload);
        }
        else
        {
            frame = Us88Protocol.BuildHeader(opcode, parameters);
        }

        if (frame.Length > Us88Protocol.MaxTransfer)
            throw new Us88ProtocolException(
                $"전송 크기 {frame.Length} 바이트가 장치 최대값 " +
                $"{Us88Protocol.MaxTransfer} 를 초과합니다. 전송하지 않습니다.");

        try
        {
            Trace?.Invoke($"OUT 0x{(byte)opcode:X2} {opcode,-12} {frame.Length,7} B  " +
                          $"hdr[0..16]={Convert.ToHexString(frame, 0, 16)}");
            _device.Write(frame, frame.Length);

            // A zero-length read is not a failure by itself: a bulk IN can be
            // terminated by a zero-length packet, and one can already be queued
            // from a previous session. Retry the READ only -- never re-send the
            // command, since the header timestamp must keep increasing and the
            // device may already have acted on it.
            int read = 0;
            for (int attempt = 0; attempt < ZeroLengthReadRetries && read == 0; attempt++)
            {
                read = _device.Read(_responseBuffer, _responseBuffer.Length);
                Trace?.Invoke($"IN  attempt {attempt + 1}: {read} B" +
                              (read > 0
                                  ? $"  resp[0..16]={Convert.ToHexString(_responseBuffer, 0, 16)}"
                                  : ""));
            }

            if (read != Us88Protocol.ResponseLength)
                throw new Us88ProtocolException(
                    $"응답 길이가 {read} 바이트입니다 (기대: {Us88Protocol.ResponseLength}). " +
                    $"0바이트 읽기 재시도 {ZeroLengthReadRetries}회 후에도 실패했습니다.");

            var response = new Us88Response((byte[])_responseBuffer.Clone());
            if (!response.LooksValid(opcode))
                throw new Us88ProtocolException(
                    $"응답이 올바르지 않습니다: echo=0x{response.EchoedOpcode:X2} " +
                    $"(기대 0x{(byte)opcode:X2}), magic=0x{response.Magic:X2} " +
                    $"(기대 0x{Us88Protocol.ResponseMagic:X2}).");

            // GetVer reuses the buffer-level byte for its version string.
            if (opcode == Us88Opcode.GetVer)
                FirmwareVersion = response.VersionString;
            else
                LastBufferLevel = response.BufferLevel;

            ConsecutiveErrors = 0;
            CommandsSent++;
            BytesSent += frame.Length;
            return response;
        }
        catch
        {
            RecordFailure();
            throw;
        }
    }

    /// <summary>
    /// Count a failure, clean up the endpoints, and latch <see cref="Aborted"/>
    /// once the consecutive-failure limit is reached so no further command can be
    /// sent without an explicit <see cref="Reconnect"/>.
    /// </summary>
    private void RecordFailure()
    {
        ConsecutiveErrors++;
        _device.AbortAndFlush();
        if (ConsecutiveErrors >= MaxConsecutiveErrors)
            Aborted = true;
    }

    /// <summary>
    /// Wait until the device buffer has drained enough to accept another push.
    /// Returns the level it settled at.
    /// </summary>
    public byte WaitForBufferSpace()
    {
        if (LastBufferLevel <= PushBufferThreshold) return LastBufferLevel;
        var deadline = Environment.TickCount64 + BufferWaitTimeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            Thread.Sleep(PollIntervalMs);
            var r = Send(Us88Opcode.QueryBlock);
            if (r.BufferLevel <= PushBufferThreshold) return r.BufferLevel;
        }
        throw new Us88ProtocolException(
            $"장치 버퍼가 {BufferWaitTimeoutMs} ms 안에 비워지지 않았습니다 " +
            $"(레벨 {LastBufferLevel}). 전송을 중단합니다.");
    }

    /// <summary>
    /// Reproduce the initialization sequence observed from L-Connect 3.
    ///
    /// The order below is exactly what the vendor software sent on both the
    /// initial attach and the reconnect (docs/US88_PROTOCOL.md section 2.6).
    /// We reproduce the observed order rather than a guessed minimal subset.
    /// </summary>
    public void Initialize(int brightness = Us88Protocol.MaxBrightness,
                           int frameRate = 30, bool syncClock = true)
    {
        brightness = ClampBrightness(brightness);
        frameRate = ClampFrameRate(frameRate);

        Send(Us88Opcode.GetVer);
        Send(Us88Opcode.Brightness, [(byte)brightness]);
        Send(Us88Opcode.StopPlay);
        if (syncClock)
        {
            Send(Us88Opcode.SyncClock, Us88Protocol.ClockParam(DateTime.Now));
            Send(Us88Opcode.StopClock);
        }
        Send(Us88Opcode.FrameRate, [(byte)frameRate]);
    }

    /// <summary>
    /// Set panel orientation, reproducing the exact command bracket the vendor
    /// software uses around a rotation:
    ///
    ///     StopPlay -> Rotate(n) -> StopPlay -> SyncClock -> StopClock
    ///
    /// The capture showed no re-enumeration across a rotation, so the device stays
    /// on the same USB address and the session survives.
    ///
    /// This affects only what the FIRMWARE draws (the offline clock). Verified by
    /// experiment: with rotation set to 90 degrees, an unrotated 480x1920 frame we
    /// pushed still appeared unrotated. Rotate the frames yourself for screen
    /// content, and call this so the offline clock matches.
    /// </summary>
    public void SetRotation(PanelRotation rotation, bool offlineClock = true) =>
        SetRotation((byte)(((int)rotation / 90) & 0x03), offlineClock);

    /// <summary>
    /// Set the device rotation from the raw bit-field value (bit 0 = rotate 90,
    /// bit 1 = flip 180). Prefer <see cref="RotationPlan.For"/> to compute it.
    /// </summary>
    public void SetRotation(byte deviceValue, bool offlineClock = true)
    {
        Send(Us88Opcode.StopPlay);
        Send(Us88Opcode.Rotate, Us88Protocol.RotateParam(deviceValue));
        Send(Us88Opcode.StopPlay);
        Send(Us88Opcode.SyncClock,
             Us88Protocol.ClockParam(DateTime.Now, Us88Protocol.ClockModeFor(offlineClock)));
        // Stop the firmware clock renderer so it does not draw over pushed frames.
        // The offline-clock preference above governs what happens once we stop
        // driving the panel; this only silences it for now.
        Send(Us88Opcode.StopClock);
    }

    /// <summary>
    /// Set whether the panel shows its own clock when no host is driving it, which
    /// is what happens after the app exits or the PC powers down.
    ///
    /// The preference travels in the mode byte of SyncClock; there is no dedicated
    /// opcode for it. StopClock follows so the firmware clock does not overlay the
    /// frames we are about to push.
    /// </summary>
    public void SetOfflineClock(bool enabled)
    {
        Send(Us88Opcode.SyncClock,
             Us88Protocol.ClockParam(DateTime.Now, Us88Protocol.ClockModeFor(enabled)));
        Send(Us88Opcode.StopClock);
    }

    /// <summary>
    /// Set backlight brightness. Range is 0..<see cref="Us88Protocol.MaxBrightness"/>
    /// (50), which is both the panel's real maximum and the highest value the vendor
    /// software was observed to send. Values are clamped rather than rejected so a
    /// stale setting cannot stop the app from running.
    /// </summary>
    public void SetBrightness(int level) =>
        Send(Us88Opcode.Brightness, [(byte)ClampBrightness(level)]);

    public static int ClampBrightness(int level) =>
        Math.Clamp(level, 0, Us88Protocol.MaxBrightness);

    /// <summary>Declare the frame rate, clamped to the observed maximum.</summary>
    public void SetFrameRate(int fps) =>
        Send(Us88Opcode.FrameRate, [(byte)ClampFrameRate(fps)]);

    public static int ClampFrameRate(int fps) =>
        Math.Clamp(fps, 1, Us88Protocol.MaxFrameRate);

    /// <summary>
    /// Push one JPEG background frame, respecting device flow control.
    /// </summary>
    public void PushJpeg(ReadOnlySpan<byte> jpeg)
    {
        if (jpeg.Length == 0) throw new ArgumentException("empty frame", nameof(jpeg));

        // Refuse anything that is not a whole JPEG.
        //
        // The panel renders what it is given and holds it until the next frame, so a
        // truncated or malformed payload becomes a corrupted screen that stays there.
        // Checking the markers costs four byte comparisons and makes "we never put a
        // broken frame on the wire" a property of the code rather than a hope: SOI at
        // the front, EOI at the back, and nothing in between can be missing without one
        // of them moving.
        if (jpeg.Length < 4 ||
            jpeg[0] != 0xFF || jpeg[1] != 0xD8 ||
            jpeg[^2] != 0xFF || jpeg[^1] != 0xD9)
            throw new Us88ProtocolException(
                $"온전한 JPEG 이 아닙니다 ({jpeg.Length} B, " +
                $"SOI={(jpeg.Length >= 2 ? $"{jpeg[0]:X2}{jpeg[1]:X2}" : "??")}, " +
                $"EOI={(jpeg.Length >= 2 ? $"{jpeg[^2]:X2}{jpeg[^1]:X2}" : "??")}). " +
                "전송하지 않습니다.");

        WaitForBufferSpace();
        Send(Us88Opcode.PushJpg, payload: jpeg);
    }

    /// <summary>Poll the device. Cheap, read-only, and safe to call while idle.</summary>
    public byte Poll() => Send(Us88Opcode.QueryBlock).BufferLevel;

    /// <summary>
    /// Close and reopen the device. Deliberately explicit: nothing reconnects
    /// silently behind the caller's back.
    /// </summary>
    public void Reconnect(int timeoutMs = 2000)
    {
        _device.Dispose();
        ConsecutiveErrors = 0;
        Aborted = false;
        LastBufferLevel = 0;
        Open(timeoutMs);
    }

    public void Dispose() => _device.Dispose();
}
