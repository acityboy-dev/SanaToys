using System.Diagnostics;
using System.IO;
using US88.Core;
using US88.Core.Capture;
using US88.Core.Led;

namespace US88Control.App;

public enum MirrorState { Stopped, Searching, Running, Error }

public sealed record MirrorStatus(
    MirrorState State,
    string Message,
    double Fps,
    int JpegBytes,
    byte BufferLevel,
    double CaptureMs,
    double ComposeMs,
    double SendMs,
    long FramesSent,
    string? Firmware);

/// <summary>
/// Owns the capture -> compose -> USB loop on its own thread.
///
/// Reconnect behaviour is the reason this is a service rather than a loop in the
/// window: the panel is a USB device that can vanish at any moment, and the whole
/// point of the project is that losing it disturbs nothing. On any device error the
/// loop drops back to Searching, retries on a timer, replays the initialization
/// sequence, and resumes -- without the user restarting anything, and without
/// touching the capture pipeline, which stays alive across reconnects.
/// </summary>
public sealed class MirrorService : IDisposable
{
    private readonly object _gate = new();
    private AppSettings _settings;
    private Thread? _thread;
    private volatile bool _run;
    private volatile bool _settingsDirty;

    /// <summary>
    /// Send the next frame even if the screen has not changed. Set whenever
    /// something the user did should become visible immediately -- a rotation, a new
    /// region, a scaling change -- because the static-screen throttle would
    /// otherwise hold the old frame on the panel.
    /// </summary>
    private volatile bool _forceFrame;

    /// <summary>Milliseconds of firmware-clock preview the UI has asked for.</summary>
    private volatile int _clockPreviewMs;


    /// <summary>Ceiling for the reconnect backoff, once immediate retries have failed.</summary>
    private const int ReconnectDelayMs = 1500;

    /// <summary>
    /// How long to wait before the next attempt to reach the panel.
    ///
    /// The first attempt is immediate. A fixed 1.5 s wait was the wrong trade: the
    /// common case is a device that is still perfectly present and answers at once, and
    /// during the wait the panel keeps displaying whatever it last received -- which
    /// after a failed write is a partial frame. Backing off only matters for a panel
    /// that is genuinely gone, and that case tolerates the delay.
    /// </summary>
    private static int ReconnectDelay(int attempt) => attempt switch
    {
        0 => 0,
        1 => 100,
        2 => 300,
        3 => 700,
        _ => ReconnectDelayMs,
    };

    /// <summary>
    /// How long Desktop Duplication may stay refused before giving up on it and
    /// switching to GDI for the rest of the session.
    ///
    /// Long enough that the ordinary causes -- a UAC prompt, a screen lock, switching
    /// users -- recover on the faster DXGI path once the secure desktop goes away.
    /// Short enough that a machine where duplication is genuinely unavailable ends up
    /// mirroring rather than sitting there doing nothing.
    /// </summary>
    private static readonly TimeSpan DxgiGiveUpAfter = TimeSpan.FromSeconds(30);

    /// <summary>Report a capture stall only after it has lasted this long.</summary>
    private static readonly TimeSpan CaptureStallReportAfter = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Pause after a failed frame before sending the next one, while keeping the device
    /// handle. Matches the 30 ms minimum gap the protocol observations record.
    /// </summary>
    private const int RetryDelayMs = 30;

    /// <summary>Include the Win32 error number, which the exception message omits.</summary>
    private static string Describe(Exception ex) =>
        ex is System.ComponentModel.Win32Exception w
            ? $"{ex.GetType().Name}: {ex.Message} (Win32 {w.NativeErrorCode})"
            : $"{ex.GetType().Name}: {ex.Message}";

    public event Action<string>? Log;
    public event Action<MirrorStatus>? StatusChanged;

    /// <summary>Latest composed frame, for the preview. Null until one is produced.</summary>
    public byte[]? LastJpeg { get; private set; }

    public MirrorState State { get; private set; } = MirrorState.Stopped;

    /// <summary>
    /// Border colours published for the LED ring. Filled from the captured frame,
    /// which is why this lives here: the pixels are already in hand, so ambient
    /// lighting costs a border scan rather than a second capture.
    /// </summary>
    public AmbientBuffer Ambient { get; } = new();

    /// <summary>Sample the border for the ring. Set by the app when ambient mode is on.</summary>
    public bool PublishAmbient { get; set; }

    private readonly LedColor[] _ambientScratch = new LedColor[LedRing.LedCount];

    public MirrorService(AppSettings settings) => _settings = settings;

    /// <summary>Replace settings while running; the loop picks them up next frame.</summary>
    public void ApplySettings(AppSettings settings)
    {
        lock (_gate)
        {
            _settings = settings;
            _settingsDirty = true;
            _forceFrame = true;
        }
    }

    private AppSettings Snapshot()
    {
        lock (_gate) return _settings;
    }

    /// <summary>
    /// Attempt to preview the panel's own firmware clock. DOES NOT WORK -- kept only
    /// so the attempt is on record, and not wired to any UI.
    ///
    /// Three things were tried on real hardware, all failed:
    ///   1. stop sending frames, keep the USB handle  -> panel froze on the last frame
    ///   2. send SyncClock with the offline-clock mode byte, then close the handle
    ///      and idle 1-3 s                            -> still the last frame
    ///   3. as (2), then physically replug the panel  -> panel sat on its boot logo
    ///
    /// (3) is the informative one: a freshly powered panel with no host does NOT
    /// enter clock mode, it waits at a logo. So the clock is not simply "what the
    /// panel does when idle". The situation where it does appear -- a panel that was
    /// being driven, then lost its host while staying powered -- suggests something
    /// arms it, and the vendor software's exit/shutdown traffic has never been
    /// captured. See docs/US88_PROTOCOL.md 2.11 before trying again.
    ///
    /// The request is queued for the loop thread rather than acted on here: only one
    /// thread may touch the USB handle.
    /// </summary>
    public void RequestOfflineClockPreview(int milliseconds = 1000) =>
        _clockPreviewMs = Math.Clamp(milliseconds, 200, 10_000);

    public void Start()
    {
        if (_thread is { IsAlive: true }) return;
        _run = true;
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "US88 mirror",
            // Above normal so frame pacing is not at the mercy of background work,
            // but never realtime: this must not starve the rest of the machine.
            Priority = ThreadPriority.AboveNormal,
        };
        _thread.Start();
    }

    public void Stop()
    {
        _run = false;
        _thread?.Join(3000);
        _thread = null;
        Report(MirrorState.Stopped, "중지됨");
    }

    private void Loop()
    {
        using var composer = new FrameComposer();
        IScreenSource? source = null;
        Us88Panel? panel = null;
        string sourceKey = "";

        // Set when duplication has been refused for long enough to stop trying. It is
        // part of the source key below, so the GDI source it produces is not
        // immediately replaced by a fresh DXGI one on the next pass.
        bool forceGdi = false;

        // Log-once state, so a stalled or failing capture reports one line rather than
        // one per iteration of a 5 ms loop.
        bool captureStalled = false;
        bool dxgiStuckReported = false;
        string? captureFault = null;

        long dumpIndex = 0;

        // Counts consecutive failed attempts to reach the panel, so the first retry is
        // immediate and only a genuinely absent device gets backed off.
        int reconnectAttempt = 0;

        var clock = Stopwatch.StartNew();
        double next = clock.Elapsed.TotalMilliseconds;
        double emaCapture = 0, emaCompose = 0, emaSend = 0, emaFps = 0;
        long frames = 0;
        int identicalRun = 0;
        int lastHash = 0;
        long lastReport = 0;
        long lastSendMs = -100000;

        try
        {
            while (_run)
            {
                var s = Snapshot();
                if (_settingsDirty)
                {
                    _settingsDirty = false;
                    // The user touched something, so stop punishing DXGI for an earlier
                    // refusal and let it be tried again.
                    forceGdi = false;
                    composer.Rotation = RotationPlan.For(s.Rotation, s.EffectiveClockRotation).HostRotation;
                    composer.Scaling = s.Scaling;
                    composer.Quality = s.JpegQuality;
                    composer.Smooth = s.SmoothScaling;
                    // The source is created further down and is still null on the first
                    // pass; the new source picks the setting up when it is constructed.
                    if (source is not null) source.DrawCursor = s.ShowCursor;
                    // Re-apply device-side settings that the user may have changed.
                    if (panel is { IsOpen: true })
                        TryApplyDeviceSettings(panel, s);
                }

                // ---- capture source ------------------------------------------
                var monitor = s.ResolveMonitor(out bool fellBack);
                if (monitor is null)
                {
                    Report(MirrorState.Error, "활성 화면이 없습니다");
                    Thread.Sleep(ReconnectDelayMs);
                    continue;
                }
                var region = s.ResolveRegion(monitor);
                var backend = forceGdi ? CaptureBackend.Gdi : s.Backend;
                var key = $"{monitor.DeviceName}|{region}|{backend}";
                if (source is null || key != sourceKey)
                {
                    source?.Dispose();
                    source = ScreenSourceFactory.Create(monitor, region, backend, out var note);
                    source.DrawCursor = s.ShowCursor;
                    sourceKey = key;
                    Log?.Invoke($"캡처 소스: {monitor.DeviceName} {region} — {note}" +
                                (fellBack ? "  [저장된 화면이 없어 기본값 사용]" : ""));
                }

                // ---- device --------------------------------------------------
                if (panel is null || !panel.IsOpen || panel.Aborted)
                {
                    panel?.Dispose();
                    panel = null;
                    Report(MirrorState.Searching, "패널을 찾는 중...");
                    try
                    {
                        var p = new Us88Panel();
                        p.Open();
                        p.Initialize(brightness: s.Brightness, frameRate: s.Fps,
                                     syncClock: false);
                        TryApplyDeviceSettings(p, s);
                        panel = p;
                        composer.Rotation = RotationPlan.For(s.Rotation, s.EffectiveClockRotation).HostRotation;
                        composer.Scaling = s.Scaling;
                        composer.Quality = s.JpegQuality;
                        composer.Smooth = s.SmoothScaling;
                        Log?.Invoke($"패널 연결됨. 펌웨어 {p.FirmwareVersion}");
                        LogToFile($"OPENED  fw={p.FirmwareVersion} fps={s.Fps} " +
                                  $"brightness={s.Brightness} rotation={s.Rotation}");
                        reconnectAttempt = 0;

                        // Whatever the panel is showing survived the disconnect, and if
                        // the disconnect followed a failed write it is a partial frame.
                        // Force the next frame out regardless of the static-screen
                        // throttle, which would otherwise leave it there for up to the
                        // idle interval.
                        _forceFrame = true;
                        Report(MirrorState.Running, "전송 중");
                    }
                    catch (DeviceBusyException)
                    {
                        Report(MirrorState.Error,
                               "다른 프로그램이 패널을 점유 중입니다 (L-Connect 종료 필요)");
                        Thread.Sleep(ReconnectDelay(reconnectAttempt++));
                        continue;
                    }
                    catch (Exception ex)
                    {
                        Report(MirrorState.Searching, $"대기 중: {ex.Message}");
                        Thread.Sleep(ReconnectDelay(reconnectAttempt++));
                        continue;
                    }
                }

                // ---- firmware clock preview ----------------------------------
                int previewMs = _clockPreviewMs;
                if (previewMs > 0)
                {
                    _clockPreviewMs = 0;
                    try
                    {
                        Log?.Invoke($"오프라인 시계 미리보기 {previewMs} ms — USB 연결을 잠시 끊습니다");

                        // Enable the offline clock, and do NOT send StopClock: that
                        // command is what silences the firmware clock.
                        panel.Send(Us88Opcode.StopPlay);
                        panel.Send(Us88Opcode.SyncClock,
                                   Us88Protocol.ClockParam(DateTime.Now,
                                       (byte)Us88ClockMode.OfflineClockOn));

                        // Then actually RELEASE the device.
                        //
                        // A first attempt only stopped sending frames and kept the
                        // WinUSB handle open; the panel simply froze on the last
                        // frame. The situations where this panel is known to show its
                        // clock -- PC powered down, vendor service stopped -- all have
                        // one thing in common: no process holds the device. So the
                        // preview has to reproduce that, not merely go quiet.
                        panel.Dispose();
                        panel = null;
                        Report(MirrorState.Searching, "오프라인 시계 미리보기 중");
                        Thread.Sleep(previewMs);

                        // Reconnecting is left to the loop below, which reopens the
                        // panel, replays the initialization sequence and restores the
                        // user's own offline-clock preference.
                        _forceFrame = true;
                        Log?.Invoke("미리보기 종료, 재연결하여 전송을 재개합니다");
                        continue;
                    }
                    catch (Exception ex)
                    {
                        Log?.Invoke($"시계 미리보기 실패: {ex.Message}");
                        panel?.Dispose();
                        panel = null;
                        continue;
                    }
                }

                // ---- one frame -----------------------------------------------
                try
                {
                    var t0 = Stopwatch.GetTimestamp();
                    CapturedFrame frame = default;
                    try
                    {
                        if (!source.TryCapture(50, out frame))
                        {
                            // No frame. For DXGI that is either "nothing moved" or
                            // "duplication is currently refused", and the second one is
                            // an ordinary, temporary condition -- the secure desktop
                            // holds the output during a UAC prompt, a screen lock or
                            // Ctrl+Alt+Del. The panel stays connected throughout.
                            if (source is DxgiScreenSource { IsUnavailable: true } dxgi)
                            {
                                var lost = dxgi.UnavailableFor;

                                // Only Auto may be overridden. Picking Dxgi explicitly
                                // means "use duplication and tell me when it refuses" --
                                // quietly dropping such a session to GDI would hide
                                // exactly what the setting exists to expose.
                                if (lost > DxgiGiveUpAfter && !forceGdi &&
                                    s.Backend == CaptureBackend.Auto)
                                {
                                    Log?.Invoke(
                                        $"DXGI 복구 실패 {lost.TotalSeconds:F0}초 — GDI 로 전환합니다" +
                                        (dxgi.UnavailableReason is { } why ? $" ({why})" : ""));
                                    forceGdi = true;
                                    continue;
                                }

                                // Backend pinned to DXGI and duplication is not coming
                                // back. Say so once, with the way out, rather than
                                // leaving the mirror quietly stalled.
                                if (lost > DxgiGiveUpAfter && s.Backend != CaptureBackend.Auto &&
                                    !dxgiStuckReported)
                                {
                                    dxgiStuckReported = true;
                                    Log?.Invoke(
                                        $"DXGI 가 {lost.TotalSeconds:F0}초째 거부되고 있습니다 — " +
                                        (dxgi.UnavailableReason ?? "원인 불명") +
                                        ". 백엔드가 DXGI 로 고정되어 자동 전환하지 않습니다. " +
                                        "AUTO 또는 GDI 를 선택하세요.");
                                }

                                if (lost > CaptureStallReportAfter && !captureStalled)
                                {
                                    captureStalled = true;
                                    Log?.Invoke("화면 캡처 일시 중단 — " +
                                                (dxgi.UnavailableReason ?? "복제 재시도 중"));
                                    Report(MirrorState.Running, "화면 캡처 대기 중");
                                }
                            }
                            Thread.Sleep(5);
                            continue;
                        }
                    }
                    catch (Exception ex)
                    {
                        // A capture fault is not a device fault. This used to fall
                        // through to the handler at the bottom of the loop, which
                        // disposed the panel and reconnected it -- blaming the USB
                        // device for a screen problem, and leaving the broken capture
                        // source in place because its key had not changed.
                        if (captureFault != ex.Message)
                        {
                            captureFault = ex.Message;
                            Log?.Invoke($"캡처 오류: {ex.Message}");
                            Report(MirrorState.Error, "화면 캡처 실패");
                        }
                        Thread.Sleep(250);
                        continue;
                    }

                    if (captureStalled || captureFault is not null)
                    {
                        captureStalled = false;
                        dxgiStuckReported = false;
                        captureFault = null;
                        Log?.Invoke("화면 캡처 재개됨");
                    }
                    var t1 = Stopwatch.GetTimestamp();

                    // Change detection. Desktop Duplication reports this exactly -- a
                    // timed-out AcquireNextFrame means the desktop did not change -- so
                    // trust that and skip hashing entirely. GDI has no such signal, so
                    // there we sample the buffer instead.
                    bool identical;
                    if (!frame.IsNew)
                    {
                        identical = true;
                    }
                    else
                    {
                        int hash = SampleHash(frame);
                        identical = hash == lastHash;
                        lastHash = hash;
                    }
                    identicalRun = identical ? Math.Min(identicalRun + 1, 1000) : 0;

                    int targetFps = s.Fps;
                    bool staticScreen = s.ThrottleWhenStatic && identical && identicalRun > s.Fps;
                    if (staticScreen)
                        targetFps = Math.Clamp(1000 / Math.Max(1, s.IdleIntervalMs), 1, s.Fps);

                    // Static screen: skip encode+send, but on a TIME basis, and still
                    // refresh at the idle rate.
                    //
                    // The first version gated this on (frames % fps) != 0. Because
                    // `frames` only advances when a frame is actually sent, that
                    // expression never changed while frames were being skipped: once
                    // it was true it stayed true, so the panel froze on whatever was
                    // last sent and setting changes never appeared.
                    long nowMs = clock.ElapsedMilliseconds;
                    long idlePeriodMs = Math.Clamp(s.IdleIntervalMs, 100, 10_000);
                    bool due = nowMs - lastSendMs >= idlePeriodMs;
                    if (staticScreen && !due && !_forceFrame)
                    {
                        next = Pace(clock, next, 1000.0 / targetFps);
                        continue;
                    }
                    _forceFrame = false;

                    var jpeg = composer.Compose(frame);
                    var t2 = Stopwatch.GetTimestamp();

                    if (s.DumpFrames > 0)
                        DumpFrame(jpeg, source, dumpIndex++ % s.DumpFrames);

                    if (PublishAmbient)
                    {
                        // Sample the COMPOSED frame, after rotation and scaling, because
                        // that is what the panel actually shows and what the ring sits
                        // around. Sampling the raw capture spread the LEDs around the
                        // source region's perimeter instead, so unless that region was
                        // 1:4 the per-edge counts were wrong and the ring did not line
                        // up with the screen.
                        LedEffects.SampleBorder(composer.OutputBuffer,
                                                Us88Protocol.PanelWidth,
                                                Us88Protocol.PanelHeight,
                                                composer.OutputStride, _ambientScratch);

                        // Account for the flip the DEVICE adds.
                        //
                        // At orientations 180 and 270 the device contributes a 180
                        // rotation of its own (0x0D bit 1), so what the panel physically
                        // shows is our composed buffer turned upside down. The ring is
                        // bolted to the panel and does not turn with it, so sampling the
                        // composed buffer alone leaves the colours exactly half a ring
                        // out of phase -- which is why an alignment tuned at 0 degrees
                        // fell apart as soon as rotation was used.
                        //
                        // Half the perimeter is half the LEDs, so the correction is a
                        // rotation of the sample array by count / 2.
                        if ((RotationPlan.For(s.Rotation, s.EffectiveClockRotation).DeviceValue & 0x02) != 0)
                            RotateHalf(_ambientScratch);

                        Ambient.Publish(_ambientScratch);
                    }

                    panel.PushJpeg(jpeg);
                    var t3 = Stopwatch.GetTimestamp();

                    LastJpeg = jpeg;
                    frames++;
                    lastSendMs = clock.ElapsedMilliseconds;

                    emaCapture = Ema(emaCapture, Ms(t0, t1));
                    emaCompose = Ema(emaCompose, Ms(t1, t2));
                    emaSend = Ema(emaSend, Ms(t2, t3));
                    double frameMs = Ms(t0, t3);
                    if (frameMs > 0) emaFps = Ema(emaFps, 1000.0 / Math.Max(frameMs, 1000.0 / targetFps));

                    if (clock.ElapsedMilliseconds - lastReport > 400)
                    {
                        lastReport = clock.ElapsedMilliseconds;
                        StatusChanged?.Invoke(new MirrorStatus(
                            MirrorState.Running, "전송 중", emaFps, jpeg.Length,
                            panel.LastBufferLevel, emaCapture, emaCompose, emaSend,
                            frames, panel.FirmwareVersion));
                        State = MirrorState.Running;
                    }

                    next = Pace(clock, next, 1000.0 / targetFps);
                }
                catch (Exception ex)
                {
                    // Any device-side failure: drop the handle and let the outer loop
                    // re-find the panel. The capture source survives untouched.
                    Log?.Invoke($"전송 오류: {Describe(ex)}");

                    // Recorded in full because the panel keeps whatever part of the
                    // frame it received before the failure, so this line is what ties a
                    // corrupt image on the panel to the transfer that produced it.
                    LogToFile($"SEND FAILED {Describe(ex)} (frame #{frames}, " +
                              $"buffer={panel?.LastBufferLevel}, " +
                              $"errors={panel?.ConsecutiveErrors}, fw={panel?.FirmwareVersion})");

                    // Keep the handle while the panel still has retry budget.
                    //
                    // Us88Panel is built for this: every failure aborts and flushes the
                    // endpoints, and it latches Aborted once consecutive failures reach
                    // MaxConsecutiveErrors. Disposing on the FIRST failure threw that
                    // away and spent about 3.6 s -- a 1.5 s wait plus reopen plus the
                    // six-command initialisation -- to recover from one bad frame.
                    //
                    // The delay is also what made the corruption visible. A failed write
                    // leaves the panel showing the part of the frame it did receive, so
                    // the next whole frame is what clears it; sending that in 30 ms
                    // instead of 3.6 s is the difference between a flicker and a
                    // corrupted screen that sits there.
                    if (panel is { IsOpen: true, Aborted: false })
                    {
                        _forceFrame = true;   // the static-screen throttle must not skip it
                        Report(MirrorState.Running, "전송 재시도");
                        Thread.Sleep(RetryDelayMs);
                        continue;
                    }

                    LogToFile($"GIVING UP on handle after {panel?.ConsecutiveErrors} " +
                              "consecutive errors -- reconnecting immediately");
                    panel?.Dispose();
                    panel = null;
                    Report(MirrorState.Searching, "재연결 중");
                    Thread.Sleep(ReconnectDelay(reconnectAttempt++));
                }
            }
        }
        finally
        {
            source?.Dispose();
            panel?.Dispose();
        }
    }

    /// <summary>
    /// Append a line to mirror.log next to the settings file.
    ///
    /// The ring has had led.log from the start and the panel has had nothing, so a
    /// transfer that failed and reconnected left no trace once the window was closed --
    /// which is exactly the event that needs identifying: the panel renders whatever
    /// part of a frame it received before the failure, so a corrupt image on the panel
    /// and a clean image in the dump means the fault was on the wire, and only the
    /// exception says which wire fault it was.
    /// </summary>
    private static void LogToFile(string line)
    {
        try
        {
            var dir = Path.GetDirectoryName(AppSettings.FilePath)!;
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "mirror.log"),
                               $"{DateTime.Now:HH:mm:ss.fff}  {line}{Environment.NewLine}");
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// Write one sent frame and the capture state that produced it.
    ///
    /// The diagnostics line matters as much as the image: it records the copy box, the
    /// covered area, the pixel format and the masked-content flag for that exact frame,
    /// so a corrupt image can be tied to what the capture believed it was doing.
    ///
    /// Never allowed to disturb mirroring -- a full disk must not stop the panel.
    /// </summary>
    private void DumpFrame(byte[] jpeg, IScreenSource? source, long slot)
    {
        try
        {
            var dir = Path.Combine(Path.GetDirectoryName(AppSettings.FilePath)!, "dump");
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, $"frame_{slot:D4}.jpg"), jpeg);
            File.AppendAllText(Path.Combine(dir, "frames.log"),
                $"{DateTime.Now:HH:mm:ss.fff} slot={slot:D4} bytes={jpeg.Length} " +
                $"{(source as DxgiScreenSource)?.LastDiagnostics ?? source?.Method}" +
                Environment.NewLine);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Where diagnostic dumps go: next to the settings file.</summary>
    private static string DumpPath(string name)
    {
        var dir = Path.GetDirectoryName(AppSettings.FilePath)!;
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    /// <summary>
    /// Rotate the ring samples by half, matching a 180-degree turn of the panel image.
    /// </summary>
    private static void RotateHalf(LedColor[] colors)
    {
        int half = colors.Length / 2;
        for (int i = 0; i < half; i++)
            (colors[i], colors[i + half]) = (colors[i + half], colors[i]);
    }


    /// <summary>
    /// Push the device-side settings: orientation (firmware UI only), brightness,
    /// and the offline-clock mode byte carried by SyncClock.
    /// </summary>
    private void TryApplyDeviceSettings(Us88Panel panel, AppSettings s)
    {
        try
        {
            panel.SetBrightness(s.Brightness);

            // One orientation, split between us and the device. See RotationPlan: the
            // device's parameter only flips images (180), never rotates them by 90,
            // but it does fully rotate the firmware's own clock -- so the device gets
            // the whole angle and we make up whatever it will not apply to pixels.
            var plan = RotationPlan.For(s.Rotation, s.EffectiveClockRotation);
            panel.SetRotation(plan.DeviceValue, offlineClock: s.OfflineClock);
        }
        catch (Exception ex)
        {
            Log?.Invoke($"장치 설정 적용 실패: {ex.Message}");
        }
    }

    private static double Ms(long from, long to) =>
        (to - from) * 1000.0 / Stopwatch.Frequency;

    private static double Ema(double previous, double sample) =>
        previous <= 0 ? sample : previous * 0.85 + sample * 0.15;

    /// <summary>
    /// Sample a few thousand pixels spread across the frame. A full hash of a
    /// multi-megabyte buffer every frame would cost more than the encode it is meant
    /// to avoid.
    /// </summary>
    private static int SampleHash(in CapturedFrame frame)
    {
        var b = frame.Buffer;
        int step = Math.Max(4, b.Length / 4096) & ~3;
        int h = 17;
        for (int i = 0; i < b.Length; i += step)
            h = h * 31 + b[i];
        return h;
    }

    /// <summary>Hold the frame period with a deadline, then return the next deadline.</summary>
    private static double Pace(Stopwatch clock, double next, double periodMs)
    {
        next += periodMs;
        double now = clock.Elapsed.TotalMilliseconds;
        if (next < now) return now;      // fell behind: do not bank credit
        while (true)
        {
            double remaining = next - clock.Elapsed.TotalMilliseconds;
            if (remaining <= 0.2) break;
            if (remaining > 3.0) Thread.Sleep(1);
            else Thread.SpinWait(200);
        }
        return next;
    }

    private void Report(MirrorState state, string message)
    {
        State = state;
        StatusChanged?.Invoke(new MirrorStatus(state, message, 0, 0, 0, 0, 0, 0, 0, null));
    }

    public void Dispose() => Stop();
}
