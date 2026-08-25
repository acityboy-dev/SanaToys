using System.Diagnostics;
using System.IO;
using US88.Core;
using US88.Core.Led;

namespace US88Control.App;

/// <summary>
/// Drives the LED ring on its own thread.
///
/// Separate from <see cref="MirrorService"/> on purpose:
///
///   * the ring is a different USB device (0416:8050) with its own exclusive WinUSB
///     handle, so it connects, fails and reconnects independently of the panel
///   * effects have to keep animating while the screen is static, whereas the mirror
///     loop deliberately throttles down to 1 Hz in that case
///   * losing one device must not disturb the other
///
/// Ambient mode reads border colours the mirror loop publishes into a shared
/// <see cref="AmbientBuffer"/>; it never reaches into the capture pipeline itself.
/// </summary>
public sealed class LedService : IDisposable
{
    private const int ReconnectDelayMs = 2000;

    /// <summary>
    /// Floor for the adaptive stream rate. Effects visibly step below this, so a ring
    /// that cannot survive 5 fps is a hardware problem to report, not to slow down for.
    /// </summary>
    private const int MinFps = 5;

    /// <summary>
    /// How long the ring must stream without a failure before the rate is raised
    /// again. Long enough that a rate which merely delays the stall is not mistaken
    /// for one that avoids it -- the observed failure period is about 3.8 s.
    /// </summary>
    private const int RateRecoveryMs = 30_000;

    /// <summary>
    /// Ceiling for the reconnect backoff.
    ///
    /// A fixed 2 s retry produced a storm: led.log shows 2,436 failures where 82.6%
    /// gave up within five packets of opening, so the app spent hours reopening a
    /// device that refused the first write every time. Backing off stops the churn and
    /// the log spam without giving up on the ring, which does come back.
    /// </summary>
    private const int MaxReconnectDelayMs = 30_000;

    /// <summary>
    /// A failure at or below this many packets means the ring refused the stream
    /// almost immediately, rather than stalling partway through a healthy run.
    /// </summary>
    private const int ImmediateFailurePackets = 5;

    /// <summary>
    /// How long the ring must hold before the rate ceiling is relaxed and a rate that
    /// failed before is worth trying again. Deliberately long: the point of the ceiling
    /// is to stop probing a rate that does not work.
    /// </summary>
    private const int RateProbeMs = 600_000;

    private readonly object _gate = new();
    private readonly AmbientBuffer _ambient;
    private LedSettings _settings;
    private Thread? _thread;
    private volatile bool _run;

    public event Action<string>? Log;

    /// <summary>Last error text, surfaced in the UI so a failing ring is not silent.</summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// Append a line to led.log next to the settings file.
    ///
    /// The ring runs on a background thread and its failures were only visible as a
    /// status line flickering between two states. A file keeps the actual exception,
    /// with its Win32 error number, where it can be read afterwards.
    /// </summary>
    private static void LogToFile(string line)
    {
        try
        {
            var dir = Path.GetDirectoryName(AppSettings.FilePath)!;
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "led.log"),
                               $"{DateTime.Now:HH:mm:ss.fff}  {line}{Environment.NewLine}");
        }
        catch (Exception)
        {
        }
    }

    public bool IsConnected { get; private set; }
    public long FramesSent { get; private set; }

    /// <summary>
    /// Average of the last frame sent, so the UI can show what is actually going to
    /// the ring. Without this, "the ring looks off" is ambiguous: ambient mode over a
    /// dark region legitimately sends near-black, and that is indistinguishable from a
    /// disconnected device unless the app reports what it transmitted.
    /// </summary>
    public LedColor LastAverage { get; private set; }

    public LedService(LedSettings settings, AmbientBuffer ambient)
    {
        _settings = settings;
        _ambient = ambient;
    }

    public void ApplySettings(LedSettings settings)
    {
        lock (_gate) _settings = settings;
    }

    private LedSettings Snapshot()
    {
        lock (_gate) return _settings;
    }

    public void Start()
    {
        if (_thread is { IsAlive: true }) return;
        _run = true;
        _thread = new Thread(Loop) { IsBackground = true, Name = "US88 LED" };
        _thread.Start();
    }

    public void Stop()
    {
        _run = false;
        _thread?.Join(2500);
        _thread = null;
    }

    private void Loop()
    {
        LedRing? ring = null;
        var colors = new LedColor[LedRing.LedCount];
        var clock = Stopwatch.StartNew();
        double next = 0;
        LedMode lastMode = (LedMode)(-1);

        // The ring's MCU stops accepting bulk OUT writes after roughly a second of
        // continuous streaming: the write times out, the cancel surfaces as Win32 31,
        // and the capture shows no STALL and no bus-level fault (docs 4.5). Whether a
        // slower stream avoids it was the open question there, untested because it
        // needed a code change.
        //
        // So the rate adapts: halve on every failure, climb back after a long clean
        // run. That mitigates the stall and, through the rate it settles at, answers
        // the question -- a rate that holds for minutes says the stall is rate-driven,
        // while failures continuing all the way down to MinFps says it is not.
        int fps = LedRing.VendorFps;
        double lastFailureMs = double.NegativeInfinity;

        // Lowest rate that has actually failed. The climb stays strictly below it,
        // because halving on failure and then climbing back unconditionally produced a
        // 15 -> 30 -> fail -> 15 loop that dropped the ring roughly every 90 seconds.
        // Capping the climb lets the rate settle where the device is stable instead.
        int failedAtFps = int.MaxValue;

        // Last frame actually put on the wire. A frame identical to it says nothing:
        // the ring holds what it was given and there is no refresh requirement, so
        // re-sending it is traffic this device is demonstrably sensitive to.
        var lastSent = new LedColor[LedRing.LedCount];
        bool haveSent = false;

        // Reconnect backoff state. Counted across failures, cleared by a good send.
        int consecutiveFailures = 0;
        bool stuckReported = false;

        try
        {
            while (_run)
            {
                var s = Snapshot();

                // Off costs nothing: send black once, then idle rather than streaming
                // 30 identical frames a second at the device.
                if (s.Mode == LedMode.Off)
                {
                    if (ring is { IsOpen: true } && lastMode != LedMode.Off)
                    {
                        try { ring.Clear(); } catch (Exception) { }
                        lastMode = LedMode.Off;
                    }
                    Thread.Sleep(200);
                    continue;
                }

                if (ring is null || !ring.IsOpen)
                {
                    ring?.Dispose();
                    ring = null;
                    IsConnected = false;
                    try
                    {
                        var r = new LedRing();
                        r.Open();
                        ring = r;
                        IsConnected = true;
                        LastError = null;
                        Log?.Invoke($"LED 링 연결됨: {LedRing.LedCount}개");
                        LogToFile($"OPENED  {r.DevicePath}");
                    }
                    catch (DeviceBusyException)
                    {
                        Log?.Invoke("LED 링이 다른 프로그램에 점유되어 있습니다 (L-Connect 종료 필요)");
                        Thread.Sleep(ReconnectDelayMs);
                        continue;
                    }
                    catch (Exception ex)
                    {
                        LastError = Describe(ex);
                        Log?.Invoke($"LED 링 대기 중: {LastError}");
                        LogToFile($"OPEN FAILED  {LastError}");
                        Thread.Sleep(ReconnectDelayMs);
                        continue;
                    }
                }

                try
                {
                    LedEffects.Render(s, clock.Elapsed.TotalSeconds, _ambient, colors);

                    if (!haveSent || !colors.AsSpan().SequenceEqual(lastSent))
                    {
                        ring.SetFrame(colors);
                        colors.CopyTo(lastSent, 0);
                        haveSent = true;
                        FramesSent++;
                    }
                    lastMode = s.Mode;

                    if (consecutiveFailures > 0)
                    {
                        if (stuckReported) Log?.Invoke("LED 링 전송 정상화됨");
                        consecutiveFailures = 0;
                        stuckReported = false;
                    }

                    // Climb back once the ring has held up for a while, so one hiccup
                    // does not pin it at the floor rate for the rest of the session.
                    double cleanMs = clock.Elapsed.TotalMilliseconds - lastFailureMs;
                    if (fps < LedRing.VendorFps && cleanMs > RateRecoveryMs)
                    {
                        int want = Math.Min(LedRing.VendorFps, fps * 2);
                        if (want < failedAtFps)
                        {
                            fps = want;
                            lastFailureMs = clock.Elapsed.TotalMilliseconds;
                            Log?.Invoke($"LED 전송률 회복: {fps} fps");
                            LogToFile($"RATE UP -> {fps} fps after {RateRecoveryMs} ms clean");
                        }
                        else if (cleanMs > RateProbeMs)
                        {
                            // Held for long enough that the ceiling is worth retesting.
                            failedAtFps = failedAtFps >= LedRing.VendorFps
                                ? int.MaxValue
                                : failedAtFps * 2;
                            lastFailureMs = clock.Elapsed.TotalMilliseconds;
                            LogToFile($"RATE CEILING relaxed to {failedAtFps} fps");
                        }
                    }

                    long ar = 0, ag = 0, ab = 0;
                    foreach (var c in colors) { ar += c.R; ag += c.G; ab += c.B; }
                    LastAverage = new LedColor((byte)(ar / colors.Length),
                                               (byte)(ag / colors.Length),
                                               (byte)(ab / colors.Length));
                }
                catch (Exception ex)
                {
                    LastError = Describe(ex);
                    long packets = ring.PacketsSent;
                    consecutiveFailures++;

                    LogToFile($"SEND FAILED at {fps} fps after {FramesSent} frames, " +
                              $"{packets} packets (failure #{consecutiveFailures}): {LastError}");

                    // Only the first failure of a run is worth a line in the UI log; the
                    // rest are the same event and used to fill the log at 3 s intervals.
                    if (consecutiveFailures == 1) Log?.Invoke($"LED 전송 오류: {LastError}");

                    // Halve the rate. This mattered when the ring stalled partway
                    // through a healthy stream; it cannot help a refusal that arrives
                    // within two packets, and the rate it settles at records which of
                    // the two is happening.
                    if (packets > ImmediateFailurePackets)
                    {
                        failedAtFps = Math.Min(failedAtFps, fps);
                        if (fps > MinFps)
                        {
                            fps = Math.Max(MinFps, fps / 2);
                            Log?.Invoke($"LED 전송률을 {fps} fps 로 낮춥니다");
                            LogToFile($"RATE DOWN -> {fps} fps (ceiling {failedAtFps})");
                        }
                    }
                    lastFailureMs = clock.Elapsed.TotalMilliseconds;

                    // The reopened ring knows nothing of the frame we think it holds,
                    // and it comes up dark, so the next frame must be sent.
                    haveSent = false;

                    // Do not spend a pipe timeout sending a farewell frame down a pipe
                    // that just refused a write.
                    ring.Faulted = true;
                    ring.Dispose();
                    ring = null;
                    IsConnected = false;

                    if (consecutiveFailures >= 5 && packets <= ImmediateFailurePackets && !stuckReported)
                    {
                        stuckReported = true;
                        Log?.Invoke(
                            "LED 링이 연결 직후부터 쓰기를 거부합니다. 열 때마다 호스트 파이프를 " +
                            "초기화하므로 장치 쪽 상태이며, 기기 전원을 다시 인가해야 풀릴 수 " +
                            "있습니다. 재시도 간격을 늘려 계속 시도합니다.");
                    }

                    // 2s, 4s, 8s, 16s, then 30s. Retrying forever is right -- the ring
                    // does recover -- but retrying every 2 s forever is not.
                    int delay = Math.Min(ReconnectDelayMs << Math.Min(consecutiveFailures - 1, 4),
                                         MaxReconnectDelayMs);
                    Thread.Sleep(delay);
                    continue;
                }

                // Hold the current rate. Sleep is enough here: unlike the panel the
                // ring carries 192 bytes a frame, so a millisecond of jitter is
                // invisible and not worth spinning a core for.
                next += 1000.0 / fps;
                double now = clock.Elapsed.TotalMilliseconds;
                if (next < now) next = now;
                int wait = (int)Math.Round(next - now);
                if (wait > 0) Thread.Sleep(wait);
            }
        }
        finally
        {
            ring?.Dispose();
            IsConnected = false;
        }
    }

    /// <summary>Exception text including the Win32 code, which is what identifies USB faults.</summary>
    private static string Describe(Exception ex) =>
        ex is System.ComponentModel.Win32Exception w
            ? $"{ex.GetType().Name}: {ex.Message} (Win32 {w.NativeErrorCode})"
            : $"{ex.GetType().Name}: {ex.Message}";

    public void Dispose() => Stop();
}
