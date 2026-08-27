using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SanaToys.ClassicCodexIcon;

public partial class ClassicCodexIconView : UserControl
{
    readonly ClassicCodexIconService _service = new();
    readonly DispatcherTimer _timer;
    bool _ready;
    bool _enabled;

    public event EventHandler<ClassicCodexIconStatus>? StatusChanged;

    public ClassicCodexIconView()
    {
        InitializeComponent();
        _enabled = LoadEnabled();
        EnabledBox.IsChecked = _enabled;
        _ready = true;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background,
            (_, _) => Refresh(), Dispatcher);
        _timer.Start();
        Loaded += (_, _) => Refresh();
    }

    void OnEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _enabled = EnabledBox.IsChecked == true;
        SaveEnabled(_enabled);
        if (_enabled) Refresh();
        else Show(_service.Apply(false));
    }

    void OnApplyNow(object sender, RoutedEventArgs e)
    {
        if (!_enabled)
        {
            EnabledBox.IsChecked = true;
            return;
        }
        Refresh();
    }

    void OnRestore(object sender, RoutedEventArgs e)
    {
        EnabledBox.IsChecked = false;
        Show(_service.Apply(false));
    }

    void Refresh()
    {
        if (_enabled)
        {
            Show(_service.Apply(true));
            return;
        }

        int[] pids = MainProcessIds("ChatGPT");
        int[] classicPids = MainProcessIds("ChatGPT Classic");
        Show(new(false, pids, classicPids, 0, false, false, false,
            pids.Length == 0 && classicPids.Length == 0
                ? "ChatGPT 프로세스를 찾지 못했습니다"
                : "아이콘과 트레이 표시명 유지가 꺼져 있습니다"));
    }

    static int[] MainProcessIds(string processName)
    {
        Process[] processes = Process.GetProcessesByName(processName);
        try
        {
            int[] result = processes.Where(process => process.MainWindowHandle != IntPtr.Zero)
                .Select(process => process.Id).Order().ToArray();
            return result.Length == 0 && processes.Length > 0 ? [processes.Min(process => process.Id)] : result;
        }
        finally
        {
            foreach (Process process in processes) process.Dispose();
        }
    }

    void Show(ClassicCodexIconStatus status)
    {
        StatusText.Text = status.Message;
        var pidParts = new List<string>(2);
        if (status.ProcessIds.Length > 0) pidParts.Add("Codex PID " + string.Join(", ", status.ProcessIds));
        if (status.ClassicProcessIds.Length > 0) pidParts.Add("Classic PID " + string.Join(", ", status.ClassicProcessIds));
        PidText.Text = pidParts.Count == 0 ? "PID —" : string.Join("  ·  ", pidParts);
        WindowCountText.Text = status.Enabled ? $"{status.PatchedWindows}개 적용" : "원래 아이콘";

        if (status.Enabled)
        {
            int names = (status.ChatGptTrayNamePatched ? 1 : 0) + (status.ClassicTrayNamePatched ? 1 : 0);
            TrayStatusText.Text = $"아이콘 {(status.TrayIconPatched ? "✓" : "—")} · 이름 {names}/2";
            TrayStatusText.ToolTip =
                $"ChatGPT → Codex: {(status.ChatGptTrayNamePatched ? "적용됨" : "감지 안 됨")}\n" +
                $"ChatGPT Classic → ChatGPT: {(status.ClassicTrayNamePatched ? "적용됨" : "감지 안 됨")}";
        }
        else
        {
            TrayStatusText.Text = "원래 아이콘 · 이름";
            TrayStatusText.ToolTip = "ChatGPT / ChatGPT Classic 원래 표시명";
        }

        bool anyProcess = status.ProcessIds.Length > 0 || status.ClassicProcessIds.Length > 0;
        string brush = !anyProcess ? "B.TextFaint" : status.Enabled ? "B.Ok" : "B.Warn";
        StatusDot.Fill = (Brush)FindResource(brush);
        StatusChanged?.Invoke(this, status);
    }

    static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SanaToys", "ClassicCodexIcon.json");

    static bool LoadEnabled()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return true;
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(SettingsPath));
            return !document.RootElement.TryGetProperty("enabled", out JsonElement enabled) || enabled.GetBoolean();
        }
        catch { return true; }
    }

    static void SaveEnabled(bool enabled)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new { enabled }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
