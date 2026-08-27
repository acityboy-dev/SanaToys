namespace SanaToys.OpenRgbKnob;

public sealed class OpenRgbKnobModule : IDisposable
{
    readonly MediaKeyHook _hook = new();
    readonly EffectsBrightnessClient _effects = new();
    bool _disposed;
    int _lastNonZeroPercent = 50;
    int _pendingSteps;
    int _pendingMute;
    int _workerRunning;

    public bool Enabled { get => _hook.Enabled; set => _hook.Enabled = value; }
    public int StepPercent { get; set; } = 5;
    public event Action<string, bool>? StatusChanged;

    public OpenRgbKnobModule() => _hook.CommandReceived += QueueCommand;

    public Task TestAsync()
    {
        try
        {
            EffectsState state = _effects.Read();
            if (state.Brightness > 0) _lastNonZeroPercent = state.Brightness;
            StatusChanged?.Invoke($"Effects 연결됨 · 활성 {state.ActiveEffects}개 · Brightness {state.Brightness}%", true);
        }
        catch (Exception ex) { StatusChanged?.Invoke(FriendlyError(ex), false); }
        return Task.CompletedTask;
    }

    void QueueCommand(MediaKnobCommand command)
    {
        if (command == MediaKnobCommand.Mute) Interlocked.Exchange(ref _pendingMute, 1);
        else Interlocked.Add(ref _pendingSteps, command == MediaKnobCommand.VolumeUp ? 1 : -1);
        StartWorker();
    }

    void StartWorker()
    {
        if (Interlocked.CompareExchange(ref _workerRunning, 1, 0) == 0)
            _ = Task.Run(ProcessPendingAsync);
    }

    async Task ProcessPendingAsync()
    {
        try
        {
            while (!_disposed)
            {
                await Task.Delay(18).ConfigureAwait(false);
                int steps = Interlocked.Exchange(ref _pendingSteps, 0);
                bool mute = Interlocked.Exchange(ref _pendingMute, 0) != 0;
                if (steps == 0 && !mute) break;

                Exception? failure = null;
                for (int attempt = 0; attempt < 3 && !_disposed; attempt++)
                {
                    try
                    {
                        EffectsState current = _effects.Read();
                        if (current.Brightness > 0) _lastNonZeroPercent = current.Brightness;
                        int target = mute
                            ? (current.Brightness > 0 ? 0 : Math.Max(StepPercent, _lastNonZeroPercent))
                            : Math.Clamp(current.Brightness + steps * StepPercent, 0, 100);
                        EffectsState changed = _effects.SetBrightness(target);
                        if (changed.Brightness > 0) _lastNonZeroPercent = changed.Brightness;
                        StatusChanged?.Invoke($"Effects Brightness {changed.Brightness}%", true);
                        failure = null;
                        break;
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                        if (attempt < 2) await Task.Delay(35 * (attempt + 1)).ConfigureAwait(false);
                    }
                }
                if (failure is not null) StatusChanged?.Invoke(FriendlyError(failure), false);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _workerRunning, 0);
            if (!_disposed && (Volatile.Read(ref _pendingSteps) != 0 || Volatile.Read(ref _pendingMute) != 0)) StartWorker();
        }
    }

    static string FriendlyError(Exception ex) => ex is System.ComponentModel.Win32Exception { NativeErrorCode: 5 }
        ? "OpenRGB가 관리자 권한으로 실행 중입니다. SanaToys도 관리자 권한으로 실행하세요."
        : "OpenRGB Effects 오류: " + ex.Message;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _hook.Dispose();
    }
}
