using System.Drawing;
using WinForms = System.Windows.Forms;

namespace US88Control.App;

/// <summary>
/// Notification-area icon with a small menu.
///
/// The app has to keep running with its window closed: it drives a USB panel
/// continuously, and a window is only how you configure it. So closing the window
/// hides it here instead of exiting, and exit is an explicit choice.
///
/// A Windows service was considered and rejected: services run in session 0 and
/// cannot capture the interactive desktop, which is the one thing this app must do.
///
/// Uses WinForms' NotifyIcon rather than hand-rolled Shell_NotifyIcon interop --
/// it is part of the desktop runtime that is already present, and it brings the
/// menu, tooltip and double-click behaviour with it.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.ToolStripMenuItem _toggleItem;
    private readonly WinForms.ToolStripMenuItem _deepLEnabledItem;
    private readonly System.Windows.Threading.DispatcherTimer _notificationResetTimer;
    private Icon? _generatedIcon;
    private string _pendingNotificationTitle = "";
    private string _pendingNotificationMessage = "";
    private WinForms.ToolTipIcon _pendingNotificationIcon;
    private bool _disposed;

    public event Action? ShowRequested;
    public event Action? ToggleMirroringRequested;
    public event Action? DeepLWindowRequested;
    public event Action<bool>? DeepLEnabledChanged;
    public event Action? ExitRequested;

    public TrayIcon()
    {
        _toggleItem = new WinForms.ToolStripMenuItem("전송 시작/중지");
        _toggleItem.Click += (_, _) => ToggleMirroringRequested?.Invoke();

        var openItem = new WinForms.ToolStripMenuItem("설정 열기");
        openItem.Click += (_, _) => ShowRequested?.Invoke();

        var deepLOpenItem = new WinForms.ToolStripMenuItem("DeepL 번역 창 열기");
        deepLOpenItem.Click += (_, _) => DeepLWindowRequested?.Invoke();
        _deepLEnabledItem = new WinForms.ToolStripMenuItem("DeepL Companion 사용")
        {
            CheckOnClick = true,
        };
        _deepLEnabledItem.CheckedChanged += (_, _) => DeepLEnabledChanged?.Invoke(_deepLEnabledItem.Checked);

        var exitItem = new WinForms.ToolStripMenuItem("종료");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add(openItem);
        menu.Items.Add(_toggleItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(deepLOpenItem);
        menu.Items.Add(_deepLEnabledItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _icon = new WinForms.NotifyIcon
        {
            Icon = BuildIcon(),
            Text = "SanaToys",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _icon.DoubleClick += (_, _) => ShowRequested?.Invoke();

        // NotifyIcon queues a new balloon behind the currently visible one. For rapid
        // window captures that makes the latest result appear only after the user
        // dismisses the old notification. Briefly withdrawing and restoring the tray
        // icon clears that shell-owned balloon session, then shows only the newest item.
        _notificationResetTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(90),
        };
        _notificationResetTimer.Tick += (_, _) =>
        {
            _notificationResetTimer.Stop();
            if (_disposed) return;
            _icon.Visible = true;
            _icon.ShowBalloonTip(3000, _pendingNotificationTitle,
                _pendingNotificationMessage, _pendingNotificationIcon);
        };
    }

    /// <summary>Tooltip text, kept short: Windows truncates beyond 63 characters.</summary>
    public void SetStatus(string text)
    {
        var s = "SanaToys - " + text;
        _icon.Text = s.Length <= 63 ? s : s[..63];
    }

    public void SetMirroring(bool running) =>
        _toggleItem.Text = running ? "전송 중지" : "전송 시작";

    public void Notify(string title, string message) =>
        Notify(title, message, WinForms.ToolTipIcon.Info);

    public void Notify(string title, string message, WinForms.ToolTipIcon icon)
    {
        if (_disposed) return;
        _pendingNotificationTitle = title;
        _pendingNotificationMessage = message;
        _pendingNotificationIcon = icon;

        _notificationResetTimer.Stop();
        _icon.Visible = false;
        _notificationResetTimer.Start();
    }

    public void SetDeepLEnabled(bool enabled)
    {
        if (_deepLEnabledItem.Checked != enabled) _deepLEnabledItem.Checked = enabled;
    }

    /// <summary>
    /// Load the shipped icon at the size Windows wants for the notification area.
    ///
    /// This used to draw two rectangles at runtime, which meant the tray showed a
    /// different mark from the taskbar and Explorer. It also fixed the size at 32 px
    /// and let Windows rescale it, which on a scaled display is where a tray icon
    /// looks worst.
    ///
    /// <c>SystemInformation.SmallIconSize</c> is DPI-aware, and the .ico carries 16,
    /// 20 and 24 px entries drawn for those sizes, so the constructor picks a real
    /// entry instead of resampling a large one.
    /// </summary>
    private Icon BuildIcon()
    {
        var size = WinForms.SystemInformation.SmallIconSize;
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/US88Control.ico");
            using var stream = System.Windows.Application.GetResourceStream(uri)?.Stream;
            if (stream is not null)
            {
                _generatedIcon = new Icon(stream, size);
                return _generatedIcon;
            }
        }
        catch (Exception)
        {
            // Fall through. A missing resource must not stop the app from reaching the
            // tray, because the tray is the only way to get the window back.
        }

        _generatedIcon = (Icon)SystemIcons.Application.Clone();
        return _generatedIcon;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notificationResetTimer.Stop();
        _icon.Visible = false;
        _icon.Dispose();
        _generatedIcon?.Dispose();
    }
}
