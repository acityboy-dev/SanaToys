using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using Microsoft.Win32;

namespace US88Control.App;

internal static class WindowsStartupManager
{
    internal const string TaskName = "SanaToys at logon";

    private const string LegacyRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string LegacyValueName = "SanaToys";

    internal static bool IsEnabled()
    {
        RemoveLegacyRunEntry();
        return RunSchtasks(["/Query", "/TN", TaskName], elevate: false) == 0;
    }

    internal static void SetEnabled(bool enabled)
    {
        RemoveLegacyRunEntry();

        string[] arguments;
        if (enabled)
        {
            string exe = Environment.ProcessPath
                ?? throw new InvalidOperationException("SanaToys 실행 파일 경로를 확인할 수 없습니다.");
            arguments =
            [
                "/Create", "/TN", TaskName,
                "/TR", $"\"{exe}\"",
                "/SC", "ONLOGON",
                "/RL", "HIGHEST",
                "/IT",
                "/F",
            ];
        }
        else
        {
            arguments = ["/Delete", "/TN", TaskName, "/F"];
        }

        int exitCode = RunSchtasks(arguments, elevate: !IsCurrentProcessElevated());
        if (exitCode != 0)
            throw new InvalidOperationException($"Windows 예약 작업 변경에 실패했습니다. (종료 코드 {exitCode})");
    }

    /// <summary>
    /// If automatic startup is configured, a normal-integrity launch must not win the
    /// single-instance mutex before the highest-privilege scheduled task. Hand it off
    /// before the mutex is created so OpenRGB control always uses matching integrity.
    /// </summary>
    internal static bool TryHandOffUnelevatedLaunch()
    {
        if (IsCurrentProcessElevated())
        {
            RemoveLegacyRunEntry();
            return false;
        }

        if (RunSchtasks(["/Query", "/TN", TaskName], elevate: false) != 0)
            return false;

        RemoveLegacyRunEntry();
        return RunSchtasks(["/Run", "/TN", TaskName], elevate: false) == 0;
    }

    internal static void RemoveLegacyRunEntry()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(LegacyRegistryKey, writable: true);
        key?.DeleteValue(LegacyValueName, throwOnMissingValue: false);
    }

    private static bool IsCurrentProcessElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static int RunSchtasks(IEnumerable<string> arguments, bool elevate)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = elevate,
            CreateNoWindow = !elevate,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        if (elevate) start.Verb = "runas";
        foreach (string argument in arguments) start.ArgumentList.Add(argument);

        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException("Windows 작업 스케줄러를 시작할 수 없습니다.");
        process.WaitForExit();
        return process.ExitCode;
    }
}
