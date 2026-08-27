using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SanaToys.ContextMenuCleaner;

public enum ContextMenuEntryKind { Command, ShellExtension, PackagedCommand }

public sealed class ContextMenuEntry : INotifyPropertyChanged
{
    bool _enabled;
    public string Name { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string AppliesTo { get; set; } = "";
    public string Detail { get; init; } = "";
    public string RegistryLocation { get; init; } = "";
    public string Source { get; init; } = "";
    public bool IsMicrosoft { get; init; }
    public ContextMenuEntryKind Kind { get; init; }
    public string KindLabel => Kind switch
    {
        ContextMenuEntryKind.ShellExtension => "셸 확장",
        ContextMenuEntryKind.PackagedCommand => "앱 패키지 메뉴",
        _ => "메뉴 명령"
    };
    public bool UsesGlobalClsidBlock => Kind != ContextMenuEntryKind.Command;
    public bool Enabled
    {
        get => _enabled;
        set { if (_enabled == value) return; _enabled = value; OnPropertyChanged(); }
    }

    internal string UserRegistryPath { get; init; } = "";
    internal string Clsid { get; init; } = "";

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
public sealed record ContextMenuUpdateResult(bool Success, string Message);

public static partial class ContextMenuCatalog
{
    const string ClassesPrefix = @"Software\Classes\";
    const string BlockedPath = @"Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked";

    static readonly (string Key, string Label)[] Targets =
    [
        ("*", "파일"),
        ("AllFilesystemObjects", "파일 및 폴더"),
        ("Directory", "폴더"),
        (@"Directory\Background", "폴더 배경"),
        ("Folder", "폴더 객체"),
        ("Drive", "드라이브"),
        ("DesktopBackground", "바탕 화면"),
    ];

    public static Task<IReadOnlyList<ContextMenuEntry>> ScanAsync(CancellationToken token = default) =>
        Task.Run(() => Scan(token), token);

    static IReadOnlyList<ContextMenuEntry> Scan(CancellationToken token)
    {
        HashSet<string> blocked = ReadBlockedClsids();
        var entries = new List<ContextMenuEntry>();
        var seenVerbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var extensions = new Dictionary<string, ContextMenuEntry>(StringComparer.OrdinalIgnoreCase);

        using RegistryKey currentUser = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default);
        using RegistryKey localMachine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Default);
        foreach ((string target, string label) in Targets)
        {
            token.ThrowIfCancellationRequested();
            ReadCommands(currentUser, "사용자", target, label, blocked, seenVerbs, entries);
            ReadCommands(localMachine, "시스템", target, label, blocked, seenVerbs, entries);
            ReadExtensions(currentUser, "사용자", target, label, blocked, extensions);
            ReadExtensions(localMachine, "시스템", target, label, blocked, extensions);
        }
        entries.AddRange(extensions.Values);
        foreach (PackagedContextMenu packaged in PackagedContextMenuScanner.Scan(token))
        {
            string normalized = packaged.Clsid.ToUpperInvariant();
            bool microsoft = packaged.Publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)
                || packaged.PackageFullName.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase);
            entries.Add(new ContextMenuEntry
            {
                Name = packaged.Name,
                Publisher = packaged.Publisher,
                AppliesTo = packaged.AppliesTo,
                Detail = $"{packaged.PackageFullName} · {packaged.VerbIds} · {packaged.Clsid}",
                RegistryLocation = "AppX package manifest",
                Source = "AppX",
                IsMicrosoft = microsoft,
                Kind = ContextMenuEntryKind.PackagedCommand,
                Enabled = !blocked.Contains(normalized),
                Clsid = packaged.Clsid,
            });
        }
        return entries
            .OrderBy(e => e.IsMicrosoft)
            .ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(e => e.AppliesTo, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    static void ReadCommands(RegistryKey hive, string source, string target, string targetLabel,
        HashSet<string> blocked, HashSet<string> seen, List<ContextMenuEntry> output)
    {
        string shellPath = $@"{ClassesPrefix}{target}\shell";
        try
        {
            using RegistryKey? shell = hive.OpenSubKey(shellPath);
            if (shell is null) return;
            foreach (string verb in shell.GetSubKeyNames())
            {
                string identity = target + "|" + verb;
                if (!seen.Add(identity)) continue; // HKCU wins over the matching HKLM verb
                using RegistryKey? key = shell.OpenSubKey(verb);
                if (key is null || HasValue(key, "ProgrammaticAccessOnly")) continue;

                string display = ResolveDisplayText(key.GetValue("MUIVerb")?.ToString());
                display = First(display, ResolveDisplayText(key.GetValue(null)?.ToString()), Humanize(verb));
                string command = "";
                using (RegistryKey? commandKey = key.OpenSubKey("command"))
                    command = commandKey?.GetValue(null)?.ToString() ?? "";
                string clsid = key.GetValue("ExplorerCommandHandler")?.ToString() ?? "";
                ComponentInfo component = !string.IsNullOrWhiteSpace(clsid)
                    ? ResolveClsid(clsid)
                    : ResolveCommand(command);
                bool disabledHere = HasValue(key, "LegacyDisable");
                string userPath = $@"{ClassesPrefix}{target}\shell\{verb}";
                bool disabledByUser = false;
                using (RegistryKey? userOverride = Registry.CurrentUser.OpenSubKey(userPath))
                    disabledByUser = userOverride is not null && HasValue(userOverride, "LegacyDisable");

                bool microsoft = IsMicrosoft(component, display, command, source);
                output.Add(new ContextMenuEntry
                {
                    Name = display,
                    Publisher = First(component.Company, microsoft ? "Microsoft Windows" : "게시자 알 수 없음"),
                    AppliesTo = targetLabel,
                    Detail = First(component.Path, command, clsid, verb),
                    RegistryLocation = $@"{HiveName(hive)}\{shellPath}\{verb}",
                    Source = source,
                    IsMicrosoft = microsoft,
                    Kind = ContextMenuEntryKind.Command,
                    Enabled = !(disabledHere || disabledByUser),
                    UserRegistryPath = userPath,
                    Clsid = clsid,
                });
            }
        }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
    }

    static void ReadExtensions(RegistryKey hive, string source, string target, string targetLabel,
        HashSet<string> blocked, Dictionary<string, ContextMenuEntry> output)
    {
        string handlersPath = $@"{ClassesPrefix}{target}\shellex\ContextMenuHandlers";
        try
        {
            using RegistryKey? handlers = hive.OpenSubKey(handlersPath);
            if (handlers is null) return;
            foreach (string handlerName in handlers.GetSubKeyNames())
            {
                using RegistryKey? handler = handlers.OpenSubKey(handlerName);
                string clsid = First(handler?.GetValue(null)?.ToString(),
                    handlerName.StartsWith('{') ? handlerName : "");
                if (!Guid.TryParse(clsid, out _)) continue;
                string normalized = clsid.ToUpperInvariant();
                if (output.TryGetValue(normalized, out ContextMenuEntry? existing))
                {
                    if (!existing.AppliesTo.Split('·').Any(x => x.Trim() == targetLabel))
                        existing.AppliesTo += " · " + targetLabel;
                    continue;
                }

                ComponentInfo component = ResolveClsid(clsid);
                string display = First(component.Name, Humanize(handlerName), clsid);
                bool microsoft = IsMicrosoft(component, display, component.Path, source);
                output[normalized] = new ContextMenuEntry
                {
                    Name = display,
                    Publisher = First(component.Company, microsoft ? "Microsoft Windows" : "게시자 알 수 없음"),
                    AppliesTo = targetLabel,
                    Detail = First(component.Path, clsid),
                    RegistryLocation = $@"{HiveName(hive)}\{handlersPath}\{handlerName}",
                    Source = source,
                    IsMicrosoft = microsoft,
                    Kind = ContextMenuEntryKind.ShellExtension,
                    Enabled = !blocked.Contains(normalized),
                    Clsid = clsid,
                };
            }
        }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
    }

    public static Task<ContextMenuUpdateResult> SetEnabledAsync(
        ContextMenuEntry entry, bool enabled, CancellationToken token = default) =>
        Task.Run(() => SetEnabled(entry, enabled), token);

    static ContextMenuUpdateResult SetEnabled(ContextMenuEntry entry, bool enabled)
    {
        try
        {
            if (entry.UsesGlobalClsidBlock)
            {
                using RegistryKey key = Registry.CurrentUser.CreateSubKey(BlockedPath, writable: true)
                    ?? throw new InvalidOperationException("셸 확장 차단 목록을 열 수 없습니다.");
                if (enabled) key.DeleteValue(entry.Clsid, throwOnMissingValue: false);
                else key.SetValue(entry.Clsid, entry.Name, RegistryValueKind.String);
            }
            else
            {
                using RegistryKey key = Registry.CurrentUser.CreateSubKey(entry.UserRegistryPath, writable: true)
                    ?? throw new InvalidOperationException("사용자 메뉴 오버레이를 열 수 없습니다.");
                if (enabled) key.DeleteValue("LegacyDisable", throwOnMissingValue: false);
                else key.SetValue("LegacyDisable", "", RegistryValueKind.String);
            }
            return new(true, enabled ? "메뉴 항목을 켰습니다." : "메뉴 항목을 껐습니다.");
        }
        catch (UnauthorizedAccessException ex)
        {
            return new(false, "현재 사용자 설정을 변경할 권한이 없습니다: " + ex.Message);
        }
        catch (Exception ex)
        {
            return new(false, "설정을 변경하지 못했습니다: " + ex.Message);
        }
    }

    static HashSet<string> ReadBlockedClsids()
    {
        var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(BlockedPath);
        if (key is null) return values;
        foreach (string name in key.GetValueNames())
            if (Guid.TryParse(name, out _)) values.Add(name.ToUpperInvariant());
        return values;
    }

    static ComponentInfo ResolveClsid(string clsid)
    {
        if (!Guid.TryParse(clsid, out _)) return new();
        using RegistryKey? key = Registry.ClassesRoot.OpenSubKey("CLSID\\" + clsid);
        string name = ResolveDisplayText(key?.GetValue(null)?.ToString());
        using RegistryKey? server = key?.OpenSubKey("InprocServer32");
        string path = ExpandPath(server?.GetValue(null)?.ToString());
        return FromFile(name, path);
    }

    static ComponentInfo ResolveCommand(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return new();
        Match match = ExecutablePathRegex().Match(Environment.ExpandEnvironmentVariables(command));
        string path = match.Success ? First(match.Groups[1].Value, match.Groups[2].Value) : "";
        if (!string.IsNullOrWhiteSpace(path) && !Path.IsPathRooted(path))
        {
            var resolved = new StringBuilder(1024);
            if (SearchPath(null, path, null, resolved.Capacity, resolved, IntPtr.Zero) > 0)
                path = resolved.ToString();
        }
        return FromFile("", path);
    }

    static ComponentInfo FromFile(string name, string path)
    {
        path = ExpandPath(path);
        string company = "";
        try
        {
            if (File.Exists(path)) company = FileVersionInfo.GetVersionInfo(path).CompanyName ?? "";
        }
        catch { }
        return new(name, company.Trim(), path);
    }

    static bool IsMicrosoft(ComponentInfo component, string name, string detail, string source)
    {
        string company = component.Company ?? "";
        string componentPath = component.Path ?? "";
        name ??= "";
        detail ??= "";
        if (company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)) return true;
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(componentPath) && componentPath.StartsWith(windows, StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Contains("Windows", StringComparison.OrdinalIgnoreCase) ||
            detail.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)) return true;
        // An unidentified machine-wide verb is treated as a Windows component. This
        // intentionally favours hiding an uncertain item over inviting users to disable
        // a built-in shell command. Identified third-party DLL/EXE paths remain visible.
        return source == "시스템" && string.IsNullOrWhiteSpace(company) &&
               string.IsNullOrWhiteSpace(componentPath);
    }

    static bool HasValue(RegistryKey key, string name) =>
        key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase);
    static string ResolveDisplayText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        string text = Environment.ExpandEnvironmentVariables(value).Trim();
        if (!text.StartsWith('@')) return text.Replace("&&", "&").Replace("&", "");
        var output = new StringBuilder(1024);
        return SHLoadIndirectString(text, output, output.Capacity, IntPtr.Zero) == 0
            ? output.ToString().Replace("&", "")
            : "";
    }
    static string ExpandPath(string? value) => Environment.ExpandEnvironmentVariables(value?.Trim().Trim('"') ?? "");
    static string Humanize(string value) => value.Replace('-', ' ').Replace('_', ' ').Trim();
    static string First(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "";
    static string HiveName(RegistryKey key) => key.Name.StartsWith("HKEY_CURRENT_USER", StringComparison.OrdinalIgnoreCase) ? "HKCU" : "HKLM";

    readonly record struct ComponentInfo(string Name = "", string Company = "", string Path = "");

    [GeneratedRegex("^\\s*(?:\"([^\"]+\\.(?:exe|com|bat|cmd))\"|([^\\s]+\\.(?:exe|com|bat|cmd)))", RegexOptions.IgnoreCase)]
    private static partial Regex ExecutablePathRegex();

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int SHLoadIndirectString(string source, StringBuilder output, int outputSize, IntPtr reserved);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int SearchPath(string? path, string fileName, string? extension,
        int bufferLength, StringBuilder buffer, IntPtr filePart);
}
