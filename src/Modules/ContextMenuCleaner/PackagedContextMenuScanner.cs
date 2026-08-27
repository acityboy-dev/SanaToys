using System.Diagnostics;
using System.Text;

namespace SanaToys.ContextMenuCleaner;

internal sealed record PackagedContextMenu(
    string Name,
    string Publisher,
    string AppliesTo,
    string PackageFullName,
    string Clsid,
    string VerbIds);

internal static partial class PackagedContextMenuScanner
{
    const string Script = """
$ErrorActionPreference = 'SilentlyContinue'
Get-AppxPackage | ForEach-Object {
    $pkg = $_
    try {
        $manifest = Get-AppxPackageManifest -Package $pkg.PackageFullName -ErrorAction Stop
        $display = [string]$manifest.Package.Properties.DisplayName
        if ([string]::IsNullOrWhiteSpace($display) -or $display.StartsWith('ms-resource:')) { $display = $pkg.Name }
        foreach ($app in @($manifest.Package.Applications.Application)) {
            foreach ($extension in @($app.Extensions.Extension)) {
                if ($extension.Category -ne 'windows.fileExplorerContextMenus') { continue }
                foreach ($item in @($extension.FileExplorerContextMenus.ItemType)) {
                    foreach ($verb in @($item.Verb)) {
                        $values = @($display, [string]$pkg.Publisher, [string]$pkg.PackageFullName,
                            [string]$item.Type, [string]$verb.Clsid, [string]$verb.Id)
                        $values = $values | ForEach-Object { ([string]$_).Replace("`t", ' ').Replace("`r", ' ').Replace("`n", ' ') }
                        [Console]::Out.WriteLine(($values -join "`t"))
                    }
                }
            }
        }
    } catch { }
}
""";

    public static IReadOnlyList<PackagedContextMenu> Scan(CancellationToken token)
    {
        var start = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -NonInteractive -EncodedCommand " +
                Convert.ToBase64String(Encoding.Unicode.GetBytes(Script)),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };

        using Process? process = Process.Start(start);
        if (process is null) return [];
        string output = process.StandardOutput.ReadToEndAsync(token).GetAwaiter().GetResult();
        process.WaitForExitAsync(token).GetAwaiter().GetResult();

        var rows = new List<Row>();
        foreach (string line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string[] fields = line.Split('\t');
            if (fields.Length < 6 || !Guid.TryParse(fields[4], out _)) continue;
            rows.Add(new(fields[0], FriendlyPublisher(fields[1]), fields[2], fields[3], fields[4], fields[5]));
        }

        return rows.GroupBy(row => $"{row.PackageFullName}\u001f{row.Clsid}", StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                Row first = group.First();
                string[] labels = group.Select(row => TargetLabel(row.Target))
                    .Distinct(StringComparer.CurrentCultureIgnoreCase).ToArray();
                string verbs = string.Join(", ", group.Select(row => row.VerbId)
                    .Distinct(StringComparer.OrdinalIgnoreCase));
                return new PackagedContextMenu(
                    FriendlyName(first.DisplayName), first.Publisher,
                    string.Join(" · ", labels), first.PackageFullName,
                    first.Clsid, verbs);
            })
            .ToArray();
    }

    static string TargetLabel(string target)
    {
        if (target.Equals(@"Directory\Background", StringComparison.OrdinalIgnoreCase)) return "폴더 배경";
        if (target.Equals("DesktopBackground", StringComparison.OrdinalIgnoreCase)) return "바탕 화면";
        if (target.Equals("Directory", StringComparison.OrdinalIgnoreCase)) return "폴더";
        if (target.Equals("Drive", StringComparison.OrdinalIgnoreCase)) return "드라이브";
        if (target == "*" || target.StartsWith('.')) return "파일";
        return target.Replace('\\', ' ');
    }

    static string FriendlyName(string value)
    {
        if (value.Equals("AdvancedMicroDevicesInc-RSXCM", StringComparison.OrdinalIgnoreCase)
            || value.Contains("AMD Radeon Software", StringComparison.OrdinalIgnoreCase))
            return "AMD Software: Adrenalin Edition";
        string name = value.Split('.').LastOrDefault() ?? value;
        return RegexSpacing().Replace(name.Replace('_', ' '), "$1 $2").Trim();
    }

    static string FriendlyPublisher(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "게시자 알 수 없음";
        string publisher = value.StartsWith("CN=", StringComparison.OrdinalIgnoreCase) ? value[3..] : value;
        int separator = publisher.IndexOf(',');
        return (separator > 0 ? publisher[..separator] : publisher).Trim();
    }

    [System.Text.RegularExpressions.GeneratedRegex("([a-z])([A-Z])")]
    private static partial System.Text.RegularExpressions.Regex RegexSpacing();

    readonly record struct Row(string DisplayName, string Publisher, string PackageFullName,
        string Target, string Clsid, string VerbId);
}

