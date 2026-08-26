using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SanaToys.CommandMedic;

public enum CommandAvailability { Available, Missing, Unknown }

public sealed class CommandFinding
{
    public required string Command { get; init; }
    public required CommandAvailability Availability { get; init; }
    public required string Detail { get; init; }
    public string? PackageName { get; set; }
    public string? PackageId { get; set; }
    public string Status => Availability switch
    {
        CommandAvailability.Available => "READY",
        CommandAvailability.Missing when PackageId is not null => "PACKAGE FOUND",
        CommandAvailability.Missing => "MISSING",
        _ => "CHECK",
    };
}

internal sealed record ParsedPowerShellCommand(string Name, string? Type, string? Source, string? Definition);

/// <summary>
/// Uses PowerShell's parser and command resolver without evaluating the submitted text.
/// The helper program is constant; user text only crosses stdin into Parser.ParseInput.
/// </summary>
internal static class PowerShellInspector
{
    private const string InspectorScript = """
        [Console]::InputEncoding = [System.Text.Encoding]::UTF8
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
        $sourceText = [Console]::In.ReadToEnd()
        $tokens = $null
        $parseErrors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseInput($sourceText, [ref]$tokens, [ref]$parseErrors)

        $scriptFunctions = @{}
        $ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true) |
            ForEach-Object { $scriptFunctions[$_.Name] = $true }

        $assignments = @($ast.FindAll({
            param($node)
            $node -is [System.Management.Automation.Language.AssignmentStatementAst] -and
            $node.Left -is [System.Management.Automation.Language.VariableExpressionAst]
        }, $true))

        $commandTypes = [System.Management.Automation.CommandTypes]::Alias -bor
                        [System.Management.Automation.CommandTypes]::Function -bor
                        [System.Management.Automation.CommandTypes]::Filter -bor
                        [System.Management.Automation.CommandTypes]::Cmdlet

        $results = foreach ($commandAst in @($ast.FindAll({
            param($node) $node -is [System.Management.Automation.Language.CommandAst]
        }, $true) | Sort-Object { $_.Extent.StartOffset })) {
            $name = $commandAst.GetCommandName()
            if ([string]::IsNullOrWhiteSpace($name) -and $commandAst.CommandElements.Count -gt 0) {
                $first = $commandAst.CommandElements[0]
                if ($first -is [System.Management.Automation.Language.StringConstantExpressionAst]) {
                    $name = $first.Value
                }
                elseif ($first -is [System.Management.Automation.Language.VariableExpressionAst]) {
                    $variableName = $first.VariablePath.UserPath
                    $assignment = $assignments | Where-Object {
                        $_.Left.VariablePath.UserPath -eq $variableName -and
                        $_.Extent.StartOffset -lt $commandAst.Extent.StartOffset
                    } | Sort-Object { $_.Extent.StartOffset } -Descending | Select-Object -First 1
                    if ($null -ne $assignment) {
                        # Resolve only a literal string assignment. Walking AST nodes is
                        # static inspection; no expression or script block is evaluated.
                        $nestedCommand = $assignment.Right.Find({
                            param($node) $node -is [System.Management.Automation.Language.CommandAst]
                        }, $true)
                        $stringNode = $assignment.Right.Find({
                            param($node) $node -is [System.Management.Automation.Language.StringConstantExpressionAst]
                        }, $true)
                        if ($null -eq $nestedCommand -and $null -ne $stringNode) { $name = $stringNode.Value }
                    }
                }
            }

            if (-not [string]::IsNullOrWhiteSpace($name)) {
                $type = $null; $source = $null; $definition = $null
                if ($scriptFunctions.ContainsKey($name)) {
                    $type = 'Function'; $source = 'script'
                }
                else {
                    $resolved = $ExecutionContext.SessionState.InvokeCommand.GetCommand($name, $commandTypes)
                    if ($null -ne $resolved) {
                        $type = [string]$resolved.CommandType
                        $source = [string]$resolved.Source
                        if ($resolved.CommandType -eq [System.Management.Automation.CommandTypes]::Alias) {
                            $definition = [string]$resolved.Definition
                        }
                    }
                }
                [pscustomobject]@{ Name = [string]$name; Type = $type; Source = $source; Definition = $definition }
            }
        }
        ConvertTo-Json -Compress -InputObject @($results)
        """;

    public static async Task<IReadOnlyList<ParsedPowerShellCommand>> InspectAsync(string source, CancellationToken cancellationToken)
    {
        string? shell = FindPowerShell();
        if (shell is null) throw new InvalidOperationException("PowerShell 명령 해석기를 찾지 못했습니다.");
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(InspectorScript));
        var utf8WithoutBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var info = new ProcessStartInfo(shell)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, CreateNoWindow = true, StandardInputEncoding = utf8WithoutBom,
            StandardOutputEncoding = utf8WithoutBom, StandardErrorEncoding = utf8WithoutBom,
        };
        foreach (string argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded })
            info.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = info };
        process.Start();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.StandardInput.WriteAsync(source.AsMemory(), cancellationToken);
        process.StandardInput.Close();
        await process.WaitForExitAsync(cancellationToken);
        string output = await stdout;
        string error = await stderr;
        if (process.ExitCode != 0) throw new InvalidOperationException(LastUsefulLine(error));
        if (string.IsNullOrWhiteSpace(output)) return [];
        return JsonSerializer.Deserialize<ParsedPowerShellCommand[]>(output,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
    }

    private static string? FindPowerShell()
    {
        string? modern = ExecutableLocator.Find("pwsh");
        if (modern is not null) return modern;
        string legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        return File.Exists(legacy) ? legacy : ExecutableLocator.Find("powershell");
    }

    private static string LastUsefulLine(string text) => text.Replace("\r", "")
        .Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim() ?? "PowerShell 분석기 오류";
}

public static class CommandAnalyzer
{
    private static readonly Dictionary<string, (string Name, string Id)> PackageHints =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["git"] = ("Git", "Git.Git"), ["gh"] = ("GitHub CLI", "GitHub.cli"),
            ["node"] = ("Node.js LTS", "OpenJS.NodeJS.LTS"), ["npm"] = ("Node.js LTS", "OpenJS.NodeJS.LTS"),
            ["npx"] = ("Node.js LTS", "OpenJS.NodeJS.LTS"), ["python"] = ("Python 3", "Python.Python.3.13"),
            ["python3"] = ("Python 3", "Python.Python.3.13"), ["pip"] = ("Python 3", "Python.Python.3.13"),
            ["pip3"] = ("Python 3", "Python.Python.3.13"), ["pwsh"] = ("PowerShell", "Microsoft.PowerShell"),
            ["code"] = ("Visual Studio Code", "Microsoft.VisualStudioCode"), ["docker"] = ("Docker Desktop", "Docker.DockerDesktop"),
            ["kubectl"] = ("Kubernetes kubectl", "Kubernetes.kubectl"), ["terraform"] = ("HashiCorp Terraform", "Hashicorp.Terraform"),
            ["go"] = ("Go", "GoLang.Go"), ["java"] = ("Microsoft OpenJDK 21", "Microsoft.OpenJDK.21"),
            ["javac"] = ("Microsoft OpenJDK 21", "Microsoft.OpenJDK.21"), ["rustc"] = ("Rustup", "Rustlang.Rustup"),
            ["cargo"] = ("Rustup", "Rustlang.Rustup"), ["cmake"] = ("CMake", "Kitware.CMake"),
            ["7z"] = ("7-Zip", "7zip.7zip"), ["jq"] = ("jq", "jqlang.jq"),
            ["yq"] = ("yq", "MikeFarah.yq"), ["bat"] = ("bat", "sharkdp.bat"),
            ["fzf"] = ("fzf", "junegunn.fzf"), ["ffmpeg"] = ("FFmpeg", "Gyan.FFmpeg"),
        };

    public static async Task<IReadOnlyList<CommandFinding>> AnalyzeAsync(string script, CancellationToken cancellationToken = default)
    {
        var parsed = await PowerShellInspector.InspectAsync(StripPrompts(script), cancellationToken);
        return parsed.GroupBy(command => command.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => Inspect(group.First())).ToArray();
    }

    private static CommandFinding Inspect(ParsedPowerShellCommand command)
    {
        if (!string.IsNullOrWhiteSpace(command.Type))
        {
            string detail = $"PowerShell {command.Type}";
            if (!string.IsNullOrWhiteSpace(command.Definition)) detail += $" → {command.Definition}";
            else if (!string.IsNullOrWhiteSpace(command.Source)) detail += $" · {command.Source}";
            return new CommandFinding { Command = command.Name, Availability = CommandAvailability.Available, Detail = detail };
        }

        string? path = ExecutableLocator.Find(command.Name);
        if (path is not null)
            return new CommandFinding { Command = command.Name, Availability = CommandAvailability.Available, Detail = $"External application · {path}" };

        var finding = new CommandFinding
        {
            Command = command.Name, Availability = CommandAvailability.Missing,
            Detail = "External command · 현재 PATH에서 찾지 못함",
        };
        if (PackageHints.TryGetValue(Path.GetFileNameWithoutExtension(command.Name), out var package))
        {
            finding.PackageName = package.Name; finding.PackageId = package.Id;
        }
        return finding;
    }

    private static string StripPrompts(string script) => string.Join('\n', script.Replace("\r", "").Split('\n').Select(line =>
        Regex.Replace(line, @"^\s*(?:PS\s+[^>\r\n]*>|>>)\s*", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)));
}

internal static class ExecutableLocator
{
    public static string? Find(string command)
    {
        string expanded = Environment.ExpandEnvironmentVariables(command);
        if (expanded.Contains('\\') || expanded.Contains('/'))
        {
            try { string full = Path.GetFullPath(expanded); return File.Exists(full) ? full : null; }
            catch { return null; }
        }
        string[] extensions = Path.HasExtension(command) ? [""] :
            (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT;.COM")
            .Split(';', StringSplitOptions.RemoveEmptyEntries).Concat([".PS1"])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            foreach (string extension in extensions)
                try { string candidate = Path.Combine(directory.Trim('"'), command + extension); if (File.Exists(candidate)) return candidate; }
                catch { }
        return null;
    }
}

public sealed record WingetSearchResult(string Name, string Id);

public static partial class WingetClient
{
    public static bool IsAvailable => FindWinget() is not null;

    public static async Task<WingetSearchResult?> SearchAsync(string query, CancellationToken cancellationToken)
    {
        string? winget = FindWinget();
        if (winget is null) return null;
        var byCommand = await RunAsync(winget,
            ["search", "--command", query, "--source", "winget", "--count", "20", "--accept-source-agreements", "--disable-interactivity"],
            cancellationToken);
        var candidates = byCommand.ExitCode == 0 ? ParseResults(byCommand.Output) : [];
        if (candidates.Count == 0)
        {
            var broad = await RunAsync(winget,
                ["search", "--query", query, "--source", "winget", "--count", "20", "--accept-source-agreements", "--disable-interactivity"],
                cancellationToken);
            if (broad.ExitCode != 0) return null;
            candidates = ParseResults(broad.Output);
        }
        return candidates.OrderByDescending(candidate => Score(candidate, query)).ThenBy(candidate => candidate.Id.Length).FirstOrDefault();
    }

    public static async Task<(int ExitCode, string Output)> InstallAsync(string packageId, CancellationToken cancellationToken)
    {
        if (!PackageIdRegex().IsMatch(packageId)) return (-1, "안전하지 않은 패키지 ID입니다.");
        string? winget = FindWinget();
        if (winget is null) return (-1, "winget.exe를 찾지 못했습니다.");
        return await RunAsync(winget,
            ["install", "--id", packageId, "--exact", "--source", "winget", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"],
            cancellationToken);
    }

    private static string? FindWinget()
    {
        string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        return File.Exists(alias) ? alias : ExecutableLocator.Find("winget");
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string fileName, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = info };
        process.Start();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return (process.ExitCode, (await stdout) + (await stderr));
    }

    private static List<WingetSearchResult> ParseResults(string output)
    {
        var results = new List<WingetSearchResult>();
        string[] lines = output.Replace("\r", "").Split('\n');
        int separator = Array.FindIndex(lines, line => line.Trim().Length >= 3 && line.Trim().All(c => c is '-' or ' '));
        if (separator < 0) return results;
        foreach (string line in lines.Skip(separator + 1))
        {
            var columns = Regex.Split(line.Trim(), @"\s{2,}").Where(x => x.Length > 0).ToArray();
            if (columns.Length >= 2 && PackageIdRegex().IsMatch(columns[1])) results.Add(new(columns[0], columns[1]));
        }
        return results;
    }

    private static int Score(WingetSearchResult candidate, string query)
    {
        string idTail = candidate.Id.Split('.').Last();
        if (idTail.Equals(query, StringComparison.OrdinalIgnoreCase)) return 100;
        if (candidate.Name.Equals(query, StringComparison.OrdinalIgnoreCase)) return 90;
        if (candidate.Id.Contains($".{query}", StringComparison.OrdinalIgnoreCase)) return 75;
        if (candidate.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) return 60;
        return 10;
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._+-]{1,127}$")]
    private static partial Regex PackageIdRegex();
}
