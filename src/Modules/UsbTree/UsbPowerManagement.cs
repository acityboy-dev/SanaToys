using System.Management;

namespace SanaToys.UsbTree;

/// <summary>
/// Reads and writes the same WMI switch exposed as "Allow the computer to turn off
/// this device to save power" on Device Manager's Power Management tab.
/// </summary>
public static class UsbPowerManagement
{
    internal sealed record Entry(string InstanceName, bool Enabled);

    internal static IReadOnlyDictionary<string, Entry> ReadCatalog()
    {
        var entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\wmi", "SELECT InstanceName, Enable FROM MSPower_DeviceEnable");
            using ManagementObjectCollection results = searcher.Get();
            foreach (ManagementObject item in results)
            {
                string instanceName = item["InstanceName"]?.ToString() ?? "";
                if (string.IsNullOrWhiteSpace(instanceName)) continue;
                bool enabled = item["Enable"] is bool value && value;
                var entry = new Entry(instanceName, enabled);
                entries[NormalizeInstanceId(instanceName)] = entry;
            }
        }
        catch (ManagementException) { }
        catch (UnauthorizedAccessException) { }
        return entries;
    }

    public static Task<PowerUpdateResult> SetAsync(
        string wmiInstanceName, bool enabled, CancellationToken cancellationToken = default) =>
        Task.Run(() => Set(wmiInstanceName, enabled, cancellationToken), cancellationToken);

    static PowerUpdateResult Set(string wmiInstanceName, bool enabled, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(wmiInstanceName))
            return new(false, false, "이 장치의 전원 관리 항목을 찾을 수 없습니다.");

        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\wmi", "SELECT * FROM MSPower_DeviceEnable");
            using ManagementObjectCollection results = searcher.Get();
            foreach (ManagementObject item in results)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!string.Equals(item["InstanceName"]?.ToString(), wmiInstanceName,
                        StringComparison.OrdinalIgnoreCase))
                    continue;

                item["Enable"] = enabled;
                item.Put();
                return new(true, false, enabled
                    ? "Windows가 절전을 위해 이 장치를 끌 수 있습니다."
                    : "이 장치의 자동 전원 끄기를 차단했습니다.");
            }
            return new(false, false, "Windows 전원 관리 항목이 더 이상 존재하지 않습니다.");
        }
        catch (UnauthorizedAccessException ex)
        {
            return new(false, true, "이 설정을 변경하려면 SanaToys를 관리자 권한으로 실행해야 합니다. " + ex.Message);
        }
        catch (ManagementException ex) when (ex.ErrorCode is ManagementStatus.AccessDenied or ManagementStatus.PrivilegeNotHeld)
        {
            return new(false, true, "이 설정을 변경하려면 SanaToys를 관리자 권한으로 실행해야 합니다.");
        }
        catch (ManagementException ex)
        {
            return new(false, false, "Windows 전원 관리 설정을 변경하지 못했습니다: " + ex.Message);
        }
    }

    internal static string NormalizeInstanceId(string instanceName)
    {
        string value = instanceName.Trim();
        int underscore = value.LastIndexOf('_');
        if (underscore > value.LastIndexOf('\\') &&
            int.TryParse(value.AsSpan(underscore + 1), out _))
            value = value[..underscore];
        return value;
    }
}

public sealed record PowerUpdateResult(bool Success, bool RequiresElevation, string Message);
