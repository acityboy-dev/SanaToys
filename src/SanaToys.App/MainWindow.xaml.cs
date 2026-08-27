using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using DeepLCompanion;
using SanaToys.OpenRgbKnob;
using SanaToys.UsbTree;
using System.Windows.Interop;
using MediaBrush = System.Windows.Media.Brush;
using US88.Core;
using US88.Core.Capture;
using US88.Core.Led;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using MessageBox = System.Windows.MessageBox;

namespace US88Control.App;

public partial class MainWindow : Window
{
    private const string StartupRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "SanaToys";

    private readonly AppSettings _settings = AppSettings.Load();
    private readonly MirrorService _service;
    private readonly DispatcherTimer _previewTimer;
    private readonly DispatcherTimer _openRgbProcessTimer;
    private readonly TrayIcon _tray = new();
    private readonly LedService _led;
    private DeepLModule? _deepL;
    private readonly OpenRgbKnobModule _openRgbKnob = new();
    private readonly UsbNativeEnumerator _usbEnumerator = new();
    private readonly DispatcherTimer _usbRefreshDebounce;
    private UsbSnapshot _usbSnapshot = UsbSnapshot.Empty;
    private UsbNode? _selectedUsbNode;
    private bool _loadingUsbPowerSetting;
    private HwndSource? _windowSource;
    private bool _usbRefreshRunning;
    private bool _usbRefreshQueued;
    private List<MonitorInfo> _monitors = [];
    private bool _loading = true;

    /// <summary>Set only by the tray's Exit item, so closing the window can hide it.</summary>
    private bool _exiting;

    public MainWindow()
    {
        InitializeComponent();
        ClassicCodexIconPanel.StatusChanged += (_, status) =>
        {
            ClassicCodexIconNavDot.Fill = (MediaBrush)FindResource(status.Enabled ? "B.Ok" : "B.TextFaint");
            ClassicCodexIconNavDot.ToolTip = status.Message;
        };
        WindowCapturePanel.NotificationRequested += (title, message, isError) =>
            _tray.Notify(title, message, isError
                ? System.Windows.Forms.ToolTipIcon.Error
                : System.Windows.Forms.ToolTipIcon.Info);
_service = new MirrorService(_settings);
        _service.Log += OnLog;
        _service.StatusChanged += OnStatus;

        // The ring runs on its own thread and its own USB handle, but it reads border
        // colours the mirror loop publishes, so it is constructed from that buffer.
        _led = new LedService(_settings.ToLedSettings(), _service.Ambient);
        _led.Log += OnLog;

        // The preview decodes the last JPEG a couple of times a second. Doing it per
        // frame would add work to the UI thread for no benefit on a 90px thumbnail.
        _previewTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500),
        };
        _previewTimer.Tick += (_, _) =>
        {
            UpdatePreview();
            UpdateLedStatus();
        };

        _openRgbProcessTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(2),
        };
        _openRgbProcessTimer.Tick += (_, _) => UpdateOpenRgbProcessStatus();
        _openRgbProcessTimer.Start();
        UpdateOpenRgbProcessStatus();

        _usbRefreshDebounce = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(650),
        };
        _usbRefreshDebounce.Tick += (_, _) =>
        {
            _usbRefreshDebounce.Stop();
            _ = RefreshUsbTreeAsync();
        };

        _tray.ShowRequested += RestoreFromTray;
        _tray.ToggleMirroringRequested += () => OnStartStop(this, new RoutedEventArgs());
        _tray.DeepLWindowRequested += ShowDeepLWindow;
        _tray.DeepLEnabledChanged += SetDeepLEnabled;
        _tray.ExitRequested += ExitApplication;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnWindowLoaded;
        Closing += OnWindowClosing;
        StateChanged += OnWindowStateChanged;
        PreviewKeyDown += OnWindowKeyDown;
        SizeChanged += OnResponsiveSizeChanged;
    }

    /// <summary>Minimising also gets out of the taskbar, matching the tray model.</summary>
    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && _settings.CloseToTray)
            HideToTray(notify: false);
    }

    private void HideToTray(bool notify)
    {
        Hide();
        ShowInTaskbar = false;
        if (notify && _settings.NotifyWhenHidden)
            _tray.Notify("SanaToys", "트레이에서 계속 실행 중입니다. 종료는 트레이 메뉴에서.");
    }

    private void RestoreFromTray()
    {
        ShowInTaskbar = true;
        Show();
        WindowState = WindowState.Normal;
        Activate();

        // Belt and braces against a window that comes back with nothing drawn in it.
        // Hiding before the first render is the cause (see StartHiddenAfterFirstRender);
        // forcing a layout pass here also covers a surface lost some other way.
        InvalidateVisual();
        UpdateLayout();
    }

    /// <summary>
    /// Go to the tray, but not before the window has painted once.
    ///
    /// Hiding a window WPF has never rendered leaves its composition surface empty, and
    /// the next Show() presents that emptiness: the window comes up black and stays
    /// black until something forces a full redraw. Starting minimised did exactly that,
    /// so the first open after boot was a black rectangle.
    ///
    /// ContentRendered fires after the first frame reaches the screen, which is the
    /// condition that matters. To avoid a window flashing on the desktop at boot, that
    /// frame is drawn off-screen: the position is parked far to the left, restored once
    /// the render has happened, and only then is the window hidden.
    /// </summary>
    private void StartHiddenAfterFirstRender()
    {
        double left = Left, top = Top;
        Left = -32000;
        Top = -32000;

        void Once(object? sender, EventArgs e)
        {
            ContentRendered -= Once;
            HideToTray(notify: false);
            Left = left;
            Top = top;
        }
        ContentRendered += Once;
    }

    private void ExitApplication()
    {
        _exiting = true;
        Close();
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        ScalingBox.ItemsSource = Enum.GetValues<ScalingMode>();
        BackendBox.ItemsSource = Enum.GetValues<CaptureBackend>();
        PanelRotation[] rotations =
        [
            PanelRotation.None, PanelRotation.Cw90, PanelRotation.Deg180, PanelRotation.Ccw270,
        ];
        RotationBox.ItemsSource = rotations;
        // A separate array: two ComboBoxes sharing one ItemsSource would share a
        // selection too.
        ClockRotationBox.ItemsSource = new[]
        {
            PanelRotation.None, PanelRotation.Cw90, PanelRotation.Deg180, PanelRotation.Ccw270,
        };

        RefreshMonitors(selectSaved: true);
        ScalingBox.SelectedItem = _settings.Scaling;
        BackendBox.SelectedItem = _settings.Backend;
        RotationBox.SelectedItem = _settings.Rotation;
        ClockRotationBox.SelectedItem = _settings.EffectiveClockRotation;
        ApplyPreviewRotation();
        FpsSlider.Value = _settings.Fps;
        BrightnessSlider.Value = _settings.Brightness;
        ThrottleBox.IsChecked = _settings.ThrottleWhenStatic;
        IdleIntervalBox.Text = _settings.IdleIntervalMs.ToString();
        SmoothBox.IsChecked = _settings.SmoothScaling;
        QualitySlider.Value = _settings.JpegQuality;
        CursorBox.IsChecked = _settings.ShowCursor;
        OfflineClockBox.IsChecked = _settings.OfflineClock;
        AutoStartMirrorBox.IsChecked = _settings.AutoStartMirroring;
        StartMinimisedBox.IsChecked = _settings.StartMinimised;
        WindowsStartupBox.IsChecked = IsWindowsStartupEnabled();
        DeepLEnabledBox.IsChecked = _settings.DeepLCompanionEnabled;
        OpenRgbKnobEnabledBox.IsChecked = _settings.OpenRgbKnobEnabled;
        OpenRgbStepSlider.Value = _settings.OpenRgbKnobStepPercent;
        OpenRgbStepText.Text = $"{_settings.OpenRgbKnobStepPercent}%";
        _openRgbKnob.StepPercent = _settings.OpenRgbKnobStepPercent;
        _openRgbKnob.Enabled = _settings.OpenRgbKnobEnabled;

        // Every control must be populated BEFORE _loading is cleared. The change
        // handlers write the UI back into the settings, so a control still holding its
        // default at that moment overwrites a good saved value with a blank one --
        // which is exactly what happened to the LED colour and brightness.
        CloseToTrayBox.IsChecked = _settings.CloseToTray;
        NotifyWhenHiddenBox.IsChecked = _settings.NotifyWhenHidden;

        LedModeBox.ItemsSource = Enum.GetValues<LedMode>();
        LedModeBox.SelectedItem = _settings.LedMode;
        LedColorBox.Text = _settings.LedColor;
        LedBrightnessSlider.Value = _settings.LedBrightness;
        LedSpeedSlider.Value = _settings.LedSpeed;
        LedOffsetBox.Text = _settings.LedOffset.ToString();
        LedReverseBox.IsChecked = _settings.LedReverse;

        _loading = false;
        UpdateOpenRgbNavStatus();
        _tray.SetDeepLEnabled(_settings.DeepLCompanionEnabled);
        if (_settings.DeepLCompanionEnabled) StartDeepLModule();
        if (_settings.OpenRgbKnobEnabled) _ = _openRgbKnob.TestAsync();
        UpdateLabels();
        UpdateLedSwatch();
        Log($"설정 파일: {AppSettings.FilePath}");
        _ = RefreshUsbTreeAsync();

        _led.Start();
        _service.PublishAmbient = _settings.LedMode == LedMode.Ambient;
        if (_settings.AutoStartMirroring) StartMirroring();
        if (App.ForceTray || (_settings.StartMinimised && !App.ForceShow))
        {
            StartHiddenAfterFirstRender();
        }
        else if (App.ForceShow)
        {
            // Briefly topmost is the reliable way for a process to raise its own new
            // window; SetForegroundWindow from outside is refused by the foreground lock.
            Show();
            WindowState = WindowState.Normal;
            Topmost = true;
            Activate();
            Topmost = false;
        }
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // Closing the window must not stop the panel. Only the tray's Exit item, or a
        // Windows shutdown, actually tears the app down.
        if (!_exiting && _settings.CloseToTray)
        {
            e.Cancel = true;
            SaveSettings();
            HideToTray(notify: true);
            return;
        }

        _previewTimer.Stop();
        _openRgbProcessTimer.Stop();
        _usbRefreshDebounce.Stop();
        if (_windowSource is not null) _windowSource.RemoveHook(OnWindowMessage);
        _led.Dispose();
        _service.Dispose();
        _deepL?.Dispose();
        _deepL = null;
        _openRgbKnob.Dispose();
        _tray.Dispose();
        SaveSettings();
    }

    private void StartDeepLModule()
    {
        if (_deepL is not null) return;
        _deepL = new DeepLModule();
        _deepL.NotificationRequested += (title, message, icon) => _tray.Notify(title, message, icon);
        UpdateDeepLNavStatus();
    }

    private void SetDeepLEnabled(bool enabled)
    {
        if (_loading) return;
        _settings.DeepLCompanionEnabled = enabled;
        if (DeepLEnabledBox.IsChecked != enabled) DeepLEnabledBox.IsChecked = enabled;
        if (enabled) StartDeepLModule();
        else
        {
            _deepL?.Dispose();
            _deepL = null;
        }
        _tray.SetDeepLEnabled(enabled);
        UpdateDeepLNavStatus();
        SaveSettings();
    }

    private void OnDeepLEnabledChanged(object sender, RoutedEventArgs e) =>
        SetDeepLEnabled(DeepLEnabledBox.IsChecked == true);

    private void ShowDeepLWindow()
    {
        if (_deepL is null) SetDeepLEnabled(true);
        _deepL?.ShowWindow();
    }

    private void OnOpenDeepL(object sender, RoutedEventArgs e) => ShowDeepLWindow();
    private async void OnOpenRgbEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool enabled = OpenRgbKnobEnabledBox.IsChecked == true;
        _settings.OpenRgbKnobEnabled = enabled;
        _openRgbKnob.Enabled = enabled;
        UpdateOpenRgbNavStatus();
        SaveSettings();
        if (enabled) await _openRgbKnob.TestAsync();
        else UpdateOpenRgbProcessStatus();
    }

    private void OnOpenRgbStepChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpenRgbStepText is null) return;
        int step = Math.Clamp((int)Math.Round(e.NewValue), 1, 25);
        OpenRgbStepText.Text = $"{step}%";
        _openRgbKnob.StepPercent = step;
        if (_loading) return;
        _settings.OpenRgbKnobStepPercent = step;
        SaveSettings();
    }
    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        _windowSource = HwndSource.FromHwnd(handle);
        _windowSource?.AddHook(OnWindowMessage);
        ApplyRoundedWindowCorners(handle);
    }

    /// <summary>
    /// Ask the Windows 11 compositor for native rounded corners. WindowChrome's radius
    /// remains as the Windows 10 fallback; DWM owns the real HWND silhouette where the
    /// newer API is available and automatically removes rounding while maximised.
    /// </summary>
    private static void ApplyRoundedWindowCorners(IntPtr handle)
    {
        const int DwmwaWindowCornerPreference = 33;
        const int DwmwcpRound = 2;
        int preference = DwmwcpRound;
        try
        {
            _ = DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference,
                ref preference, Marshal.SizeOf<int>());
        }
        catch (EntryPointNotFoundException) { }
        catch (DllNotFoundException) { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd, int attribute, ref int value, int valueSize);

    private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmDeviceChange = 0x0219;
        if (message == WmDeviceChange)
        {
            _usbRefreshDebounce.Stop();
            _usbRefreshDebounce.Start();
        }
        return IntPtr.Zero;
    }

    private async Task RefreshUsbTreeAsync()
    {
        if (_usbRefreshRunning) { _usbRefreshQueued = true; return; }
        _usbRefreshRunning = true;
        try
        {
            do
            {
                _usbRefreshQueued = false;
                UsbRefreshButton.IsEnabled = false;
                UsbCountText.Text = "USB 토폴로지 검색 중…";
                UsbTreeNavDot.Fill = (MediaBrush)FindResource("B.Warn");
                try
                {
                    _usbSnapshot = await _usbEnumerator.CaptureAsync();
                    ApplyUsbFilter();
                    UsbCountText.Text = $"{_usbSnapshot.Controllers.Count} controllers · {_usbSnapshot.DeviceCount} devices · {_usbSnapshot.CapturedAt:HH:mm:ss}";
                    UsbTreeNavDot.Fill = (MediaBrush)FindResource("B.Ok");
                }
                catch (Exception ex)
                {
                    UsbTopologyTree.ItemsSource = null;
                    UsbCountText.Text = "USB 토폴로지 읽기 실패";
                    UsbDetailTitle.Text = "USB Tree 오류";
                    UsbDetailSubtitle.Text = ex.Message;
                    UsbRawText.Text = ex.ToString();
                    UsbTreeNavDot.Fill = (MediaBrush)FindResource("B.Bad");
                }
                finally { UsbRefreshButton.IsEnabled = true; }
            } while (_usbRefreshQueued);
        }
        finally { _usbRefreshRunning = false; }
    }

    private void ApplyUsbFilter() =>
        UsbTopologyTree.ItemsSource = UsbTreeFilter.Apply(_usbSnapshot.Controllers, UsbSearchBox.Text);

    private void OnUsbSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (UsbTopologyTree is not null) ApplyUsbFilter();
    }

    private async void OnUsbRefresh(object sender, RoutedEventArgs e) => await RefreshUsbTreeAsync();

    private void OnUsbNodeSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        _selectedUsbNode = e.NewValue as UsbNode;
        if (_selectedUsbNode is null) return;
        UsbDetailTitle.Text = _selectedUsbNode.Name;
        UsbDetailSubtitle.Text = _selectedUsbNode.Subtitle;
        UsbPropertyList.ItemsSource = _selectedUsbNode.Properties;
        UsbRawText.Text = _selectedUsbNode.TechnicalText();

        _loadingUsbPowerSetting = true;
        try
        {
            UsbPowerManagementPanel.Visibility = _selectedUsbNode.PowerManagementAvailable
                ? Visibility.Visible
                : Visibility.Collapsed;
            UsbAllowPowerOffBox.IsChecked = _selectedUsbNode.AllowComputerToTurnOff;
            UsbAllowPowerOffBox.IsEnabled = _selectedUsbNode.PowerManagementAvailable;
            UsbPowerManagementStatus.Text = _selectedUsbNode.PowerManagementAvailable
                ? "Windows 장치 전원 관리 설정과 연결됨"
                : "이 장치는 Windows 전원 관리 옵션을 제공하지 않습니다";
        }
        finally { _loadingUsbPowerSetting = false; }
    }

    private async void OnUsbPowerSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingUsbPowerSetting || _selectedUsbNode is not { PowerManagementAvailable: true } node)
            return;

        bool requested = UsbAllowPowerOffBox.IsChecked == true;
        bool previous = node.AllowComputerToTurnOff;
        UsbAllowPowerOffBox.IsEnabled = false;
        UsbPowerManagementStatus.Text = "Windows 전원 관리 설정을 적용하는 중…";
        try
        {
            PowerUpdateResult result = await UsbPowerManagement.SetAsync(
                node.PowerManagementInstanceName, requested);
            if (result.RequiresElevation)
                result = await SetUsbPowerWithElevationAsync(
                    node.PowerManagementInstanceName, requested);
            if (result.Success)
            {
                node.AllowComputerToTurnOff = requested;
                int propertyIndex = node.Properties.FindIndex(p => p.Name == "Allow computer to turn off");
                var property = new UsbProperty("Allow computer to turn off", requested ? "Enabled" : "Disabled");
                if (propertyIndex >= 0) node.Properties[propertyIndex] = property;
                else node.Properties.Add(property);
                UsbPropertyList.Items.Refresh();
                UsbRawText.Text = node.TechnicalText();
                UsbPowerManagementStatus.Text = result.Message;
            }
            else
            {
                _loadingUsbPowerSetting = true;
                UsbAllowPowerOffBox.IsChecked = previous;
                UsbPowerManagementStatus.Text = result.Message;
            }
        }
        catch (OperationCanceledException)
        {
            _loadingUsbPowerSetting = true;
            UsbAllowPowerOffBox.IsChecked = previous;
            UsbPowerManagementStatus.Text = "설정 변경이 취소되었습니다";
        }
        finally
        {
            _loadingUsbPowerSetting = false;
            UsbAllowPowerOffBox.IsEnabled = true;
        }
    }

    private async Task<PowerUpdateResult> SetUsbPowerWithElevationAsync(
        string instanceName, bool enabled)
    {
        MessageBoxResult answer = MessageBox.Show(this,
            "USB 전원 관리 설정을 변경하려면 관리자 권한이 필요합니다.\n\n계속할까요?",
            "USB 전원 관리", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
            return new(false, false, "관리자 권한 요청을 취소했습니다.");

        try
        {
            string executable = Environment.ProcessPath
                ?? throw new InvalidOperationException("실행 파일 경로를 확인할 수 없습니다.");
            string encodedInstance = Convert.ToBase64String(
                System.Text.Encoding.UTF8.GetBytes(instanceName));
            var startInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
            };
            startInfo.ArgumentList.Add("--set-usb-power");
            startInfo.ArgumentList.Add(encodedInstance);
            startInfo.ArgumentList.Add(enabled ? "1" : "0");
            using System.Diagnostics.Process process = System.Diagnostics.Process.Start(startInfo)
                ?? throw new InvalidOperationException("관리자 권한 프로세스를 시작하지 못했습니다.");
            await process.WaitForExitAsync();
            return process.ExitCode == 0
                ? new(true, false, enabled
                    ? "Windows가 절전을 위해 이 장치를 끌 수 있습니다."
                    : "이 장치의 자동 전원 끄기를 차단했습니다.")
                : new(false, false, $"관리자 권한 설정 작업이 실패했습니다 (exit {process.ExitCode}).");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new(false, false, "관리자 권한 요청을 취소했습니다.");
        }
        catch (Exception ex)
        {
            return new(false, false, "관리자 권한 설정 작업을 시작하지 못했습니다: " + ex.Message);
        }
    }

    private void OnCopyUsbDetails(object sender, RoutedEventArgs e)
    {
        if (_selectedUsbNode is not null) System.Windows.Clipboard.SetText(_selectedUsbNode.TechnicalText());
    }

    private void OnCopyUsbInstance(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_selectedUsbNode?.InstancePath)) System.Windows.Clipboard.SetText(_selectedUsbNode.InstancePath);
    }

    private void OnCopyUsbVidPid(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_selectedUsbNode?.VidPid)) System.Windows.Clipboard.SetText(_selectedUsbNode.VidPid);
    }
    private void UpdateOpenRgbProcessStatus()
    {
        System.Diagnostics.Process[] processes;
        try { processes = System.Diagnostics.Process.GetProcessesByName("OpenRGB"); }
        catch
        {
            OpenRgbStatusText.Text = "프로세스 확인 실패";
            OpenRgbStatusDot.Fill = (MediaBrush)FindResource("B.Bad");
            return;
        }

        try
        {
            int[] pids = processes.Select(process => process.Id).OrderBy(id => id).ToArray();
            bool running = pids.Length > 0;
            OpenRgbStatusText.Text = running ? $"실행 중 · PID {string.Join(", ", pids)}" : "실행되지 않음";
            OpenRgbStatusDot.Fill = (MediaBrush)FindResource(running ? "B.Ok" : "B.TextFaint");
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }
    private void UpdateDeepLNavStatus() =>
        DeepLNavDot.Fill = (MediaBrush)FindResource(_deepL is not null ? "B.Ok" : "B.TextFaint");

    private void UpdateOpenRgbNavStatus() =>
        OpenRgbNavDot.Fill = (MediaBrush)FindResource(_settings.OpenRgbKnobEnabled ? "B.Ok" : "B.TextFaint");

    private void OnHubTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, HubTabs) || HubTabs.SelectedItem is not TabItem selected) return;
        CurrentToolTitle.Text = (selected.Tag as string ?? "SanaToys").ToUpperInvariant();

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (HubTabs.Template.FindName("PART_SelectedContentHost", HubTabs) is not ContentPresenter host) return;
            host.BeginAnimation(OpacityProperty, null);
            var offset = new System.Windows.Media.TranslateTransform();
            host.RenderTransform = offset;
            host.Opacity = 1;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            host.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = ease,
            });
            offset.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty,
                new DoubleAnimation(24, 0, TimeSpan.FromMilliseconds(270)) { EasingFunction = ease });
        });
    }

    private void OnResponsiveSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double inset = e.NewSize.Width < 1080 ? 16 : 24;
        foreach (var tab in HubTabs.Items.OfType<TabItem>())
            if (tab.Content is ScrollViewer { Content: Grid page })
                page.Margin = new Thickness(inset, 22, inset, 22);
    }
    // ------------------------------------------------------------------ monitors

    private void RefreshMonitors(bool selectSaved)
    {
        _monitors = MonitorEnumerator.Enumerate();
        MonitorBox.ItemsSource = _monitors;
        MonitorBox.DisplayMemberPath = nameof(MonitorInfo.Display);

        MonitorInfo? select = null;
        if (selectSaved && !string.IsNullOrWhiteSpace(_settings.MonitorDeviceName))
            select = MonitorEnumerator.Find(_settings.MonitorDeviceName, _monitors);
        select ??= MonitorEnumerator.PickDefault(_monitors);
        MonitorBox.SelectedItem = select;

        if (selectSaved)
        {
            var region = CaptureRegion.TryParse(_settings.Region, out var saved) && !saved.IsEmpty
                ? saved
                : select?.Bounds ?? default;
            SetRegionBoxes(region);
        }
    }

    /// <summary>Fill the four region boxes from a region.</summary>
    private void SetRegionBoxes(CaptureRegion r)
    {
        RegionW.Text = r.Width.ToString();
        RegionH.Text = r.Height.ToString();
        RegionX.Text = r.X.ToString();
        RegionY.Text = r.Y.ToString();
    }

    /// <summary>
    /// Read the four boxes. Returns false when a value is not a number or the size is
    /// not positive, so a half-typed value cannot be applied.
    /// </summary>
    private bool TryReadRegionBoxes(out CaptureRegion region)
    {
        region = default;
        if (!int.TryParse(RegionW.Text.Trim(), out int w) ||
            !int.TryParse(RegionH.Text.Trim(), out int h) ||
            !int.TryParse(RegionX.Text.Trim(), out int x) ||
            !int.TryParse(RegionY.Text.Trim(), out int y))
            return false;
        if (w <= 0 || h <= 0) return false;
        region = new CaptureRegion(x, y, w, h);
        return true;
    }

    /// <summary>Enter applies the region immediately, without restarting the stream.</summary>
    private void OnRegionKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter && e.Key != Key.Return) return;
        e.Handled = true;
        ApplyRegionFromBoxes(fromEnter: true);
    }

    /// <summary>
    /// Applying on focus loss as well, so clicking elsewhere after typing does not
    /// silently discard the edit.
    /// </summary>
    private void OnRegionLostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        ApplyRegionFromBoxes(fromEnter: false);
    }

    private void ApplyRegionFromBoxes(bool fromEnter)
    {
        if (!TryReadRegionBoxes(out var region))
        {
            if (fromEnter) Log("영역 값이 올바르지 않습니다. 크기는 1 이상의 정수여야 합니다.");
            return;
        }
        if (region.ToString() == _settings.Region) return;   // nothing changed
        ApplyAndSave();
        Log($"영역 적용: {region}");
    }

    private void OnRefreshMonitors(object sender, RoutedEventArgs e)
    {
        RefreshMonitors(selectSaved: true);
        Log($"화면 {_monitors.Count}개 검색됨");
    }

    private MonitorInfo? SelectedMonitor => MonitorBox.SelectedItem as MonitorInfo;

    private void OnMonitorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || SelectedMonitor is null) return;
        // Changing the monitor invalidates a region that pointed at the old one.
        if (!TryReadRegionBoxes(out var r) ||
            r.X < SelectedMonitor.X || r.Y < SelectedMonitor.Y ||
            r.Right > SelectedMonitor.Bounds.Right || r.Bottom > SelectedMonitor.Bounds.Bottom)
        {
            SetRegionBoxes(SelectedMonitor.Bounds);
        }
        ApplyAndSave();
    }

    private void OnRegionFull(object sender, RoutedEventArgs e)
    {
        if (SelectedMonitor is null) return;
        SetRegionBoxes(SelectedMonitor.Bounds);
        ApplyAndSave();
        Log($"영역 적용: {SelectedMonitor.Bounds}");
    }

    private void OnRegionAspect(object sender, RoutedEventArgs e)
    {
        if (SelectedMonitor is null) return;
        // Aspect depends on orientation: rotated 90/270 the panel is effectively
        // landscape, so the useful source region is landscape too.
        var rotation = (PanelRotation)(RotationBox.SelectedItem ?? PanelRotation.None);
        var (cw, ch) = rotation.CanvasSize();
        var fitted = SelectedMonitor.Bounds.CenterCropToAspect((double)cw / ch);
        SetRegionBoxes(fitted);
        ApplyAndSave();
        Log($"비율 맞춤 영역: {fitted}  (캔버스 {cw}x{ch})");
    }

    private void OnRegionDrag(object sender, RoutedEventArgs e)
    {
        var overlay = new RegionSelectWindow();
        if (overlay.ShowDialog() == true && overlay.Selection is { IsEmpty: false } sel)
        {
            SetRegionBoxes(sel);
            // The drag may have crossed onto a different monitor.
            var hit = _monitors.FirstOrDefault(
                m => sel.X >= m.X && sel.Y >= m.Y &&
                     sel.X < m.Bounds.Right && sel.Y < m.Bounds.Bottom);
            if (hit is not null) MonitorBox.SelectedItem = hit;
            ApplyAndSave();
            Log($"영역 선택: {sel}");
        }
    }

    // ------------------------------------------------------------------ settings

    private void OnSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        UpdateLabels();
        ApplyAndSave();
    }

    private void OnSettingChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        UpdateLabels();
        ApplyAndSave();
    }

    private void UpdateLabels()
    {
        FpsText.Text = $"{(int)FpsSlider.Value} fps";
        QualityText.Text = $"{(int)QualitySlider.Value}";
        BrightnessText.Text = $"{(int)BrightnessSlider.Value} / {Us88Protocol.MaxBrightness}";
    }

    private void CollectSettings()
    {
        _settings.MonitorDeviceName = SelectedMonitor?.DeviceName ?? "";
        // Keep the last good region if the boxes are mid-edit, so a partially typed
        // number cannot wipe a working configuration.
        if (TryReadRegionBoxes(out var region)) _settings.Region = region.ToString();
        _settings.Fps = (int)FpsSlider.Value;
        _settings.Brightness = (int)BrightnessSlider.Value;
        _settings.Rotation = (PanelRotation)(RotationBox.SelectedItem ?? PanelRotation.None);
        _settings.ClockRotation = (PanelRotation)(ClockRotationBox.SelectedItem ?? _settings.Rotation);
        _settings.Scaling = (ScalingMode)(ScalingBox.SelectedItem ?? ScalingMode.Fill);
        _settings.Backend = (CaptureBackend)(BackendBox.SelectedItem ?? CaptureBackend.Auto);
        _settings.ThrottleWhenStatic = ThrottleBox.IsChecked == true;
        _settings.SmoothScaling = SmoothBox.IsChecked == true;
        _settings.JpegQuality = (int)QualitySlider.Value;
        if (int.TryParse(IdleIntervalBox.Text.Trim(), out int idleMs))
            _settings.IdleIntervalMs = Math.Clamp(idleMs, 100, 10_000);
        _settings.ShowCursor = CursorBox.IsChecked == true;
        _settings.OfflineClock = OfflineClockBox.IsChecked == true;
        _settings.AutoStartMirroring = AutoStartMirrorBox.IsChecked == true;
        _settings.StartMinimised = StartMinimisedBox.IsChecked == true;
        _settings.CloseToTray = CloseToTrayBox.IsChecked == true;
        _settings.NotifyWhenHidden = NotifyWhenHiddenBox.IsChecked == true;
    }

    private void ApplyAndSave()
    {
        CollectSettings();
        _service.ApplySettings(_settings);
        SaveSettings();
    }

    private void SaveSettings()
    {
        try
        {
            CollectSettings();
            _settings.Save();
        }
        catch (Exception ex)
        {
            Log($"설정 저장 실패: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ start/stop

    private void OnStartStop(object sender, RoutedEventArgs e)
    {
        if (_service.State == MirrorState.Stopped) StartMirroring();
        else StopMirroring();
    }

    private void StartMirroring()
    {
        ApplyAndSave();
        _service.Start();
        _previewTimer.Start();
        StartStopButton.Content = "전송 중지";
        _tray.SetMirroring(true);
    }

    private void StopMirroring()
    {
        _service.Stop();
        // Keep ticking: the LED ring runs independently of mirroring and its status
        // line should stay live.
        if (_settings.LedMode == LedMode.Off) _previewTimer.Stop();
        StartStopButton.Content = "전송 시작";
        _tray.SetMirroring(false);
        _tray.SetStatus("중지됨");
    }

    // ---------------------------------------------------------------------- LED

    private void OnLedSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        ApplyLedSettings();
    }

    private void OnLedSettingChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        ApplyLedSettings();
    }

    // ---------------- colour picker ----------------
    //
    // Hue, saturation and value are the picker's state rather than RGB: dragging in the
    // square must not change the hue, and a grey has no hue to recover from its RGB, so
    // reconstructing HSV from the colour on every move would make the field jump.

    private double _hue;      // 0..360
    private double _sat;      // 0..1
    private double _val;      // 0..1

    private void OnSwatchClick(object sender, MouseButtonEventArgs e)
    {
        var parts = LedColorBox.Text.Split(',');
        if (parts.Length == 3 &&
            byte.TryParse(parts[0].Trim(), out byte r) &&
            byte.TryParse(parts[1].Trim(), out byte g) &&
            byte.TryParse(parts[2].Trim(), out byte b))
            (_hue, _sat, _val) = ToHsv(r, g, b);

        RefreshPicker();
        ColorPopup.IsOpen = true;
    }

    private void OnSvMouseDown(object sender, MouseButtonEventArgs e)
    {
        SvCanvas.CaptureMouse();
        SetSvFrom(e.GetPosition(SvCanvas));
    }

    private void OnSvMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && SvCanvas.IsMouseCaptured)
            SetSvFrom(e.GetPosition(SvCanvas));
    }

    private void OnHueMouseDown(object sender, MouseButtonEventArgs e)
    {
        HueCanvas.CaptureMouse();
        SetHueFrom(e.GetPosition(HueCanvas));
    }

    private void OnHueMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && HueCanvas.IsMouseCaptured)
            SetHueFrom(e.GetPosition(HueCanvas));
    }

    /// <summary>
    /// Commit when the drag ends, not during it. The ring is driven over USB from a
    /// worker thread; sending a new colour on every mouse move would push hundreds of
    /// writes through it for one gesture.
    /// </summary>
    private void OnPickerMouseUp(object sender, MouseButtonEventArgs e)
    {
        SvCanvas.ReleaseMouseCapture();
        HueCanvas.ReleaseMouseCapture();
        ApplyHex(PaletteHexBox.Text, close: false);
    }

    private void SetSvFrom(System.Windows.Point p)
    {
        _sat = Math.Clamp(p.X / SvCanvas.Width, 0, 1);
        _val = Math.Clamp(1 - p.Y / SvCanvas.Height, 0, 1);
        RefreshPicker();
    }

    private void SetHueFrom(System.Windows.Point p)
    {
        _hue = Math.Clamp(p.X / HueCanvas.Width, 0, 1) * 360;
        RefreshPicker();
    }

    /// <summary>Redraw the field, the markers and the readouts from the current HSV.</summary>
    private void RefreshPicker()
    {
        var (r, g, b) = FromHsv(_hue, _sat, _val);
        var (hr, hg, hb) = FromHsv(_hue, 1, 1);

        SvBase.Fill = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromRgb(hr, hg, hb));
        PickerPreview.Background = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromRgb(r, g, b));

        double x = _sat * SvCanvas.Width;
        double y = (1 - _val) * SvCanvas.Height;
        Canvas.SetLeft(SvMarker, x - SvMarker.Width / 2);
        Canvas.SetTop(SvMarker, y - SvMarker.Height / 2);
        Canvas.SetLeft(SvMarkerOuter, x - SvMarkerOuter.Width / 2);
        Canvas.SetTop(SvMarkerOuter, y - SvMarkerOuter.Height / 2);

        Canvas.SetLeft(HueMarker, _hue / 360 * HueCanvas.Width - HueMarker.Width / 2);

        string hex = $"{r:X2}{g:X2}{b:X2}";
        PaletteHexBox.Text = hex;
        PaletteHexText.Text = "#" + hex;
    }

    private void OnPaletteHexKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (TryParseHex(PaletteHexBox.Text, out byte r, out byte g, out byte b))
        {
            (_hue, _sat, _val) = ToHsv(r, g, b);
            RefreshPicker();
        }
        ApplyHex(PaletteHexBox.Text, close: true);
        e.Handled = true;
    }

    private void OnPaletteHexApply(object sender, RoutedEventArgs e)
    {
        if (TryParseHex(PaletteHexBox.Text, out byte r, out byte g, out byte b))
        {
            (_hue, _sat, _val) = ToHsv(r, g, b);
            RefreshPicker();
        }
        ApplyHex(PaletteHexBox.Text, close: true);
    }

    /// <summary>
    /// Push a colour into the existing R,G,B field and commit through the same path a
    /// typed value takes, so one place validates and applies a colour.
    /// </summary>
    private void ApplyHex(string? hex, bool close)
    {
        if (!TryParseHex(hex, out byte r, out byte g, out byte b)) return;
        LedColorBox.Text = $"{r},{g},{b}";
        LedColorBox.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, LedColorBox));
        if (close) ColorPopup.IsOpen = false;
    }

    /// <summary>Accepts RRGGBB or RGB, with or without a leading #.</summary>
    private static bool TryParseHex(string? text, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        var t = (text ?? "").Trim().TrimStart('#');
        if (t.Length == 3) t = string.Concat(t[0], t[0], t[1], t[1], t[2], t[2]);
        if (t.Length != 6) return false;
        const System.Globalization.NumberStyles Hex = System.Globalization.NumberStyles.HexNumber;
        return byte.TryParse(t[..2], Hex, null, out r)
            && byte.TryParse(t[2..4], Hex, null, out g)
            && byte.TryParse(t[4..], Hex, null, out b);
    }

    private static (double H, double S, double V) ToHsv(byte r, byte g, byte b)
    {
        double rd = r / 255.0, gd = g / 255.0, bd = b / 255.0;
        double max = Math.Max(rd, Math.Max(gd, bd)), min = Math.Min(rd, Math.Min(gd, bd));
        double d = max - min;

        double h = 0;
        if (d > 0)
        {
            if (max == rd) h = 60 * (((gd - bd) / d + 6) % 6);
            else if (max == gd) h = 60 * ((bd - rd) / d + 2);
            else h = 60 * ((rd - gd) / d + 4);
        }
        return (h, max == 0 ? 0 : d / max, max);
    }

    private static (byte R, byte G, byte B) FromHsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        double c = v * s;
        double x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        double m = v - c;

        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return ((byte)Math.Round((r + m) * 255),
                (byte)Math.Round((g + m) * 255),
                (byte)Math.Round((b + m) * 255));
    }

    private void OnLedColorLostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        ApplyLedSettings();
    }

    private void ApplyLedSettings()
    {
        _settings.LedMode = (LedMode)(LedModeBox.SelectedItem ?? LedMode.Off);
        // Keep the last valid colour if the box is empty or mid-edit. Persisting an
        // unparseable string would silently lose the user's colour, which is how the
        // saved LedColor ended up blank once already.
        var colorText = LedColorBox.Text.Trim();
        if (AppSettings.IsValidColor(colorText)) _settings.LedColor = colorText;
        _settings.LedBrightness = (int)LedBrightnessSlider.Value;
        _settings.LedSpeed = (int)LedSpeedSlider.Value;
        if (int.TryParse(LedOffsetBox.Text.Trim(), out int offset))
            _settings.LedOffset = ((offset % 60) + 60) % 60;
        _settings.LedReverse = LedReverseBox.IsChecked == true;

        // Border sampling only runs when something actually wants it.
        _service.PublishAmbient = _settings.LedMode == LedMode.Ambient;

        _led.ApplySettings(_settings.ToLedSettings());
        UpdateLedSwatch();
        SaveSettings();
    }

    private void UpdateLedSwatch()
    {
        var c = _settings.ToLedSettings().Color;
        LedColorSwatch.Background = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromRgb(c.R, c.G, c.B));
        UpdateLedColorAvailability();
        UpdateLedStatus();
    }

    /// <summary>
    /// Only the effects that paint one colour take the colour setting. Rainbow and its
    /// wave generate hues themselves, Ambient reads them off the screen, Align uses fixed
    /// markers, and Off sends black. Leaving the field live for those invited the
    /// reasonable-but-wrong conclusion that the colour was being ignored by a bug.
    /// </summary>
    private void UpdateLedColorAvailability()
    {
        var mode = (LedMode)(LedModeBox.SelectedItem ?? _settings.LedMode);
        bool uses = mode is LedMode.Static or LedMode.Breathing;

        LedColorGroup.IsEnabled = uses;
        // A disabled Border draws no differently on its own, so dim the group explicitly.
        LedColorGroup.Opacity = uses ? 1.0 : 0.3;
        LedColorUnusedNote.Visibility = uses ? Visibility.Collapsed : Visibility.Visible;

        // A popup left open over a control that just went dead would keep accepting
        // clicks that no longer mean anything.
        if (!uses) ColorPopup.IsOpen = false;
    }

    /// <summary>
    /// Report what the ring is actually being sent, not just whether it is open.
    /// Ambient mode over dark content sends near-black on purpose, and that looks
    /// exactly like a dead device unless the numbers are visible.
    /// </summary>
    private void UpdateLedStatus()
    {
        if (!_led.IsConnected)
        {
            LedStatusText.Text = "링 미연결";
            return;
        }
        var a = _led.LastAverage;
        var err = _led.LastError;
        LedStatusText.Text = $"연결됨 · {_led.FramesSent} 프레임 · 평균 RGB {a.R},{a.G},{a.B}" +
                             (a.R + a.G + a.B < 24 ? "  (거의 검정 — 소스가 어둡습니다)" : "") +
                             (err is null ? "" : $"   최근 오류: {err}");
    }

    // ------------------------------------------------------------------ status UI

    private void OnLog(string message) =>
        Dispatcher.BeginInvoke(() => Log(message));

    private void Log(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        LogBox.AppendText(line + Environment.NewLine);
        // Keep the log bounded: this app is meant to run for days.
        if (LogBox.LineCount > 500)
            LogBox.Text = string.Join(Environment.NewLine,
                LogBox.Text.Split(Environment.NewLine).TakeLast(300));
        LogBox.ScrollToEnd();
    }

    private static System.Windows.Media.SolidColorBrush Brush(string hex) =>
        new((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));

    /// <summary>
    /// Drag the window by its title bar. A double click toggles maximise, matching what
    /// the system caption bar this replaces would have done.
    /// </summary>
    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            OnMaximiseClick(sender, e);
            return;
        }
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    // ------------------------------------------------------------------ flourishes

    private static readonly Key[] Konami =
    [
        Key.Up, Key.Up, Key.Down, Key.Down, Key.Left, Key.Right, Key.Left, Key.Right,
        Key.B, Key.A,
    ];
    private int _konamiAt;
    private int _versionClicks;
    private readonly DateTime _started = DateTime.Now;

    // The last few characters typed into the window, for word triggers. Kept short on
    // purpose: it only ever has to match a handful of four-character words.
    private readonly char[] _typed = new char[8];
    private bool _hexMode;

    /// <summary>
    /// Swallow the button press so the title bar does not start a window drag. The panel
    /// itself opens on the button RELEASE: a StaysOpen=false popup opened on the press
    /// treats the release that follows as a click outside itself and shuts again.
    /// </summary>
    private void OnTitleClaimClick(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void OnAboutClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;

        var v = typeof(MainWindow).Assembly.GetName().Version;
        VersionText.Text = v is null ? "v1.0" : $"v{v.Major}.{v.Minor}.{v.Build}";
        UptimeText.Text = Uptime();
        AboutPopup.IsOpen = !AboutPopup.IsOpen;
    }

    private string Uptime()
    {
        var up = DateTime.Now - _started;
        return up.TotalHours >= 1
            ? $"{(int)up.TotalHours}h {up.Minutes:00}m"
            : $"{up.Minutes}m {up.Seconds:00}s";
    }

    /// <summary>Seven clicks on the version reveals a compact SanaToys hub summary.</summary>
    private void OnVersionClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        // Reveal once and stay revealed. Counting past the threshold would fire the
        // reveal again on every further click.
        if (SecretBlock.Visibility == Visibility.Visible) return;
        if (++_versionClicks < 7) return;

        string[] tools = HubTabs.Items.OfType<TabItem>()
            .Select(item => item.Tag as string)
            .Where(tag => !string.IsNullOrWhiteSpace(tag) && tag != "General")
            .Cast<string>()
            .ToArray();
        string toolLines = string.Join("\n", tools.Chunk(2)
            .Select(row => string.Join(" · ", row)));
        SecretBlock.Text =
            $"TOYBOX // {tools.Length} TOOLS LOADED\n" +
            toolLines + "\n" +
            $".NET {Environment.Version.Major} · {RuntimeInformation.ProcessArchitecture} · {Uptime()}";
        SecretBlock.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// Konami code: run the accent mark through the hue wheel once. Purely cosmetic and
    /// entirely inside this process -- nothing is sent to either USB device, because a
    /// surprise on the hardware is not a joke anyone wants.
    /// </summary>
    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        // The fields reject letters outright (see InputFilter), so no amount of typing in
        // one can spell a trigger -- with a single exception: the colour hex box accepts
        // hex digits, and 1A6D is four of them. That box is skipped; everywhere else the
        // buffer stays live, because skipping on any focused field made triggers miss
        // keystrokes and left toggles out of step with the screen.
        if (!ReferenceEquals(Keyboard.FocusedElement, PaletteHexBox)) FeedTypedBuffer(e.Key);

        _konamiAt = e.Key == Konami[_konamiAt] ? _konamiAt + 1 : (e.Key == Konami[0] ? 1 : 0);
        if (_konamiAt < Konami.Length) return;
        _konamiAt = 0;

        var sweep = new System.Windows.Media.Animation.ColorAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromSeconds(5),
        };
        for (int i = 0; i <= 12; i++)
        {
            var (r, g, b) = FromHsv(i * 30, 0.85, 1.0);
            sweep.KeyFrames.Add(new System.Windows.Media.Animation.LinearColorKeyFrame(
                System.Windows.Media.Color.FromRgb(r, g, b),
                System.Windows.Media.Animation.KeyTime.FromPercent(i / 12.0)));
        }
        // Land back on the theme colour so nothing is left changed.
        sweep.FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop;
        TitleMarkBrush.BeginAnimation(System.Windows.Media.SolidColorBrush.ColorProperty, sweep);

        Log("↑ ↑ ↓ ↓ ← → ← → B A   ·   made by sana");
    }

    /// <summary>
    /// Roll a character into the buffer and act on any word that now ends it.
    /// </summary>
    private void FeedTypedBuffer(Key key)
    {
        char c = key switch
        {
            >= Key.A and <= Key.Z => (char)('a' + (key - Key.A)),
            >= Key.D0 and <= Key.D9 => (char)('0' + (key - Key.D0)),
            >= Key.NumPad0 and <= Key.NumPad9 => (char)('0' + (key - Key.NumPad0)),
            _ => '\0',
        };
        if (c == '\0') return;

        Array.Copy(_typed, 1, _typed, 0, _typed.Length - 1);
        _typed[^1] = c;
        var tail = new string(_typed);

        if (tail.EndsWith("1a6d")) ShowHeaderInspector();      // the protocol magic
        else if (tail.EndsWith("hex")) ToggleHexMode();
        else if (tail.EndsWith("sana")) SignatureFlourish();
    }

    /// <summary>
    /// Dump the wire format of the next frame header, built by the same code that talks
    /// to the panel.
    ///
    /// Nothing is transmitted: BuildHeader is pure, so this shows exactly the 512 bytes
    /// that would go out without going out. It exists because a protocol recovered from
    /// captures deserves to be inspectable from the app that uses it.
    /// </summary>
    private void ShowHeaderInspector()
    {
        int payload = _service.LastJpeg?.Length ?? 0;
        var header = Us88Protocol.BuildHeader(Us88Opcode.PushJpg,
                                              Us88Protocol.PayloadSizeParam(payload));
        var size = Us88Protocol.PayloadSizeParam(payload);

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"opcode 0x65 PushJpg   payload {payload:N0} B");
        sb.AppendLine();
        sb.AppendLine("plain 500 B");
        sb.AppendLine("  [0]       65           opcode");
        sb.AppendLine("  [1]       00");
        sb.AppendLine("  [2..4]    1A 6D        magic");
        sb.AppendLine("  [4..8]    LE u32       송신 시각 (ms, 단조 증가)");
        sb.AppendLine($"  [8..12]   {size[0]:X2} {size[1]:X2} {size[2]:X2} {size[3]:X2}  BE u32 payload");
        sb.AppendLine("  [12..500] 00           나머지는 0");
        sb.AppendLine();
        sb.AppendLine("cipher 504 B   DES-CBC/PKCS7   key = iv = \"slv3tuzx\"");
        for (int row = 0; row < 6; row++)
        {
            sb.Append($"  {row * 16:X4}  ");
            for (int i = 0; i < 16; i++) sb.Append($"{header[row * 16 + i]:X2} ");
            sb.AppendLine();
        }
        sb.AppendLine("  ....");
        sb.Append($"  [510..512] {header[510]:X2} {header[511]:X2}   WinUSB trailer");

        InspectorText.Text = sb.ToString();
        InspectorPopup.IsOpen = true;
    }

    /// <summary>
    /// Report the counters in hexadecimal. There is no reason to prefer it, which is the
    /// reason it is hidden rather than offered.
    /// </summary>
    private void ToggleHexMode() => _hexMode = !_hexMode;

    /// <summary>Two heartbeats on the accent mark, then it keeps a different colour.</summary>
    private void SignatureFlourish()
    {
        var beat = new System.Windows.Media.Animation.ColorAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(900),
        };
        var accent = (System.Windows.Media.Color)
            System.Windows.Media.ColorConverter.ConvertFromString("#5B8CFF");
        var mark = (System.Windows.Media.Color)
            System.Windows.Media.ColorConverter.ConvertFromString("#FF4D9D");
        foreach (var (colour, at) in new[]
                 {
                     (mark, 0.15), (accent, 0.30), (mark, 0.45), (accent, 0.60), (mark, 1.0),
                 })
        {
            beat.KeyFrames.Add(new System.Windows.Media.Animation.LinearColorKeyFrame(
                colour, System.Windows.Media.Animation.KeyTime.FromPercent(at)));
        }
        TitleMarkBrush.BeginAnimation(System.Windows.Media.SolidColorBrush.ColorProperty, beat);
    }

    /// <summary>
    /// Middle click on the thumbnail lays scanlines over it. The panel is a small bright
    /// strip in a dark case, and this is what that looks like to a certain kind of eye.
    /// Preview only -- the transmitted frame is untouched.
    /// </summary>
    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        ScanlineOverlay.Visibility = ScanlineOverlay.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
        e.Handled = true;
    }

    /// <summary>
    /// A slow pulse on the state dot while streaming. It says "still alive" without
    /// adding another number to read, and it stops when the stream does so a frozen app
    /// is distinguishable from a stopped one.
    /// </summary>
    private void SetDotPulse(bool on)
    {
        if (!on)
        {
            StateDot.BeginAnimation(UIElement.OpacityProperty, null);
            StateDot.Opacity = 1;
            return;
        }

        var pulse = new System.Windows.Media.Animation.DoubleAnimation(1.0, 0.3,
            new Duration(TimeSpan.FromMilliseconds(1100)))
        {
            AutoReverse = true,
            RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
            EasingFunction = new System.Windows.Media.Animation.SineEase(),
        };
        StateDot.BeginAnimation(UIElement.OpacityProperty, pulse);
    }

    private void OnMinimiseClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void OnMaximiseClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    /// <summary>
    /// Route through Close() rather than shutting down, so the existing close-to-tray
    /// handler still decides whether this hides the window or ends the app.
    /// </summary>
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnStatus(MirrorStatus s) => Dispatcher.BeginInvoke(() =>
    {
        StateText.Text = s.State switch
        {
            MirrorState.Running => "전송 중",
            MirrorState.Searching => "장치 검색 중",
            MirrorState.Error => "오류",
            _ => "중지됨",
        };
        StateDot.Fill = s.State switch
        {
            MirrorState.Running => Brush("#3DDC97"),
            MirrorState.Searching => Brush("#F0B429"),
            MirrorState.Error => Brush("#FF6B6B"),
            _ => Brush("#6B7382"),
        };
        Us88NavDot.Fill = StateDot.Fill;
        StartStopButton.Content = s.State == MirrorState.Stopped ? "전송 시작" : "전송 중지";
        SetDotPulse(s.State == MirrorState.Running);
        if (AboutPopup.IsOpen) UptimeText.Text = Uptime();
        _tray.SetMirroring(s.State != MirrorState.Stopped);
        _tray.SetStatus(s.State == MirrorState.Running
            ? $"{s.Fps:F0} fps  {s.JpegBytes / 1024} KiB"
            : StateText.Text);

        // Short lines, one topic each: the metrics live in a 316px rail, and the old
        // single wide line wrapped mid-label into something unreadable.
        MetricsText.Text = s.State != MirrorState.Running
            ? s.Message
            : _hexMode
                ? $"{s.Fps,5:F1} fps   0x{s.JpegBytes:X} B   버퍼 0x{s.BufferLevel:X}\n" +
                  $"프레임 0x{s.FramesSent:X}\n" +
                  $"capture {s.CaptureMs,5:F1}   compose {s.ComposeMs,5:F1}\n" +
                  $"send {s.SendMs,5:F1} ms\n" +
                  $"펌웨어 {s.Firmware}\n{ResourceLine()}"
                : $"{s.Fps,5:F1} fps   {s.JpegBytes / 1024,4} KiB   버퍼 {s.BufferLevel}\n" +
                  $"프레임 {s.FramesSent}\n" +
                  $"capture {s.CaptureMs,5:F1}   compose {s.ComposeMs,5:F1}\n" +
                  $"send {s.SendMs,5:F1} ms\n" +
                  $"펌웨어 {s.Firmware}\n{ResourceLine()}";
    });

    /// <summary>
    /// Working set, managed heap, handle count and GC counts. Flat numbers over a
    /// long run are the evidence that nothing accumulates; a steady climb is the
    /// signal to go looking.
    /// </summary>
    private static string ResourceLine()
    {
        var proc = System.Diagnostics.Process.GetCurrentProcess();
        return $"RAM {proc.WorkingSet64 / 1048576.0,6:F1}   heap {GC.GetTotalMemory(false) / 1048576.0,5:F1} MiB\n" +
               $"핸들 {proc.HandleCount}   스레드 {proc.Threads.Count}   " +
               $"GC {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}";
    }

    /// <summary>
    /// Cycle the preview-only rotation. Quarter turns swap the frame's proportions, so
    /// the thumbnail keeps the panel's real 1:4 shape instead of being squeezed into a
    /// portrait hole.
    /// </summary>
    private void OnPreviewRotate(object sender, RoutedEventArgs e)
    {
        _settings.PreviewRotation = _settings.PreviewRotation switch
        {
            PanelRotation.None => PanelRotation.Cw90,
            PanelRotation.Cw90 => PanelRotation.Deg180,
            PanelRotation.Deg180 => PanelRotation.Ccw270,
            _ => PanelRotation.None,
        };
        ApplyPreviewRotation();
        _settings.Save();
        UpdatePreview();
    }

    private void ApplyPreviewRotation()
    {
        int deg = (int)_settings.PreviewRotation;
        PreviewRotateButton.Content = $"{deg}°";

        bool quarter = deg is 90 or 270;
        PreviewFrame.Width = quarter ? 384 : 96;
        PreviewFrame.Height = quarter ? 96 : 384;
    }

    private void UpdatePreview()
    {
        var jpeg = _service.LastJpeg;
        if (jpeg is null || jpeg.Length == 0) return;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = new MemoryStream(jpeg, writable: false);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            // Decode small: the preview is 90 px wide, so decoding the full
            // 480x1920 would be wasted work several times a second.
            bmp.DecodePixelWidth = 120;
            bmp.EndInit();
            bmp.Freeze();
            PreviewImage.Source = bmp;

            // Show what the PANEL shows, not what we transmitted.
            //
            // At 180 and 270 the device adds a 180-degree flip of its own, so the JPEG
            // we send is upside down relative to the physical screen. Previewing the
            // raw bytes made the preview disagree with the panel, which is the opposite
            // of what a preview is for -- and it actively misled the LED alignment work.
            var flip = (RotationPlan.For(_settings.Rotation, _settings.EffectiveClockRotation).DeviceValue & 0x02) != 0;

            // On top of that, the user's own view rotation, for a panel mounted at an
            // angle. It is added here and nowhere else: the transmitted frame is
            // untouched.
            int degrees = ((flip ? 180 : 0) + (int)_settings.PreviewRotation) % 360;

            // LayoutTransform, not RenderTransform: a render transform leaves the layout
            // size alone, so a quarter turn left the image sized for the portrait frame
            // and it shrank to a strip inside the landscape one. A layout transform makes
            // the measure pass account for the rotation, so Uniform stretch fills the
            // rotated frame properly.
            PreviewImage.LayoutTransform = degrees == 0
                ? System.Windows.Media.Transform.Identity
                : new System.Windows.Media.RotateTransform(degrees);
        }
        catch (Exception)
        {
            // A partially written frame is not worth reporting; the next tick retries.
        }
    }

    // ------------------------------------------------------- Windows startup entry

    private static bool IsWindowsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(StartupRegistryKey);
        return key?.GetValue(StartupValueName) is not null;
    }

    private void OnWindowsStartupChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(StartupRegistryKey, writable: true);
            if (key is null) return;
            if (WindowsStartupBox.IsChecked == true)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return;
                key.SetValue(StartupValueName, $"\"{exe}\"");
                Log("Windows 시작 항목을 추가했습니다 (HKCU Run).");
            }
            else
            {
                key.DeleteValue(StartupValueName, throwOnMissingValue: false);
                Log("Windows 시작 항목을 제거했습니다.");
            }
        }
        catch (Exception ex)
        {
            Log($"시작 항목 변경 실패: {ex.Message}");
        }
    }
}
