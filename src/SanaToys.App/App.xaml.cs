using System.Threading;
using System.Windows;
using SanaToys.UsbTree;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;

namespace US88Control.App;

public partial class App : Application
{
    // Only one instance may run: two processes fighting over an exclusive WinUSB
    // handle would just make each other fail.
    private static Mutex? _single;

    /// <summary>
    /// Set by <c>--show</c>: start with the window up and focused, ignoring the
    /// "start in tray" setting.
    ///
    /// A window hidden with Hide() has no rendered content, so forcing it visible from
    /// outside the process — ShowWindow from a script, for instance — paints it black.
    /// Whoever wants the window on screen has to say so before startup so WPF does the
    /// showing itself. Useful for launching after a rebuild without disturbing the
    /// user's tray preference.
    /// </summary>
    public static bool ForceShow { get; private set; }

    /// <summary>
    /// Set by <c>--tray</c>: complete the first render off-screen, then hide to the
    /// notification area regardless of the saved startup preference. Build/relaunch
    /// workflows use this so the settings window never interrupts the desktop.
    /// </summary>
    public static bool ForceTray { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (TryHandleUsbPowerCommand(e.Args)) return;

        if (WindowsStartupManager.TryHandOffUnelevatedLaunch())
        {
            Shutdown();
            return;
        }

        ForceShow = e.Args.Any(a =>
            string.Equals(a, "--show", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "/show", StringComparison.OrdinalIgnoreCase));
        ForceTray = e.Args.Any(a =>
            string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "/tray", StringComparison.OrdinalIgnoreCase));

        // An explicit tray request wins if both flags were supplied accidentally.
        if (ForceTray) ForceShow = false;

        _single = new Mutex(initiallyOwned: true, "SanaToys.SingleInstance", out bool isNew);
        if (!isNew)
        {
            MessageBox.Show("SanaToys가 이미 실행 중입니다.", "SanaToys",
                            MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }
        base.OnStartup(e);
    }

    /// <summary>
    /// Narrow elevated maintenance entry point used only after the user changes the
    /// USB power checkbox. The device instance is base64 encoded, never interpreted as
    /// shell input, and no main window or resident module is started in this mode.
    /// </summary>
    private bool TryHandleUsbPowerCommand(string[] args)
    {
        int index = Array.FindIndex(args, a =>
            string.Equals(a, "--set-usb-power", StringComparison.OrdinalIgnoreCase));
        if (index < 0) return false;

        int exitCode = 2;
        try
        {
            if (index + 2 >= args.Length) throw new ArgumentException("USB power arguments are missing.");
            string instanceName = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(args[index + 1]));
            bool enabled = args[index + 2] == "1";
            PowerUpdateResult result = UsbPowerManagement.SetAsync(instanceName, enabled)
                .GetAwaiter().GetResult();
            exitCode = result.Success ? 0 : 3;
        }
        catch { exitCode = 2; }

        Shutdown(exitCode);
        return true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _single?.ReleaseMutex();
        _single?.Dispose();
        base.OnExit(e);
    }
}
