using SanaToys.CommandMedic;

const string script = """
    PS C:\work> $payload = @{ name = 'sana' }
    $payload | ForEach-Object { $_ | ConvertTo-Json -Compress }
    Get-ChildItem . | Where-Object { $_.Name } | Select-Object -First 1
    gci . | % { $_.Name }
    jq '.name' input.json; yq '.name' file.yml && bat README.md
    $picker = 'fzf'
    & $picker
    function Invoke-LocalThing { Get-Date }
    Invoke-LocalThing
    """;

var findings = await CommandAnalyzer.AnalyzeAsync(script);
var byName = findings.ToDictionary(finding => finding.Command, StringComparer.OrdinalIgnoreCase);
ReadyPowerShell("ForEach-Object", "Cmdlet"); ReadyPowerShell("ConvertTo-Json", "Cmdlet");
ReadyPowerShell("Get-ChildItem", "Cmdlet"); ReadyPowerShell("Where-Object", "Cmdlet");
ReadyPowerShell("Select-Object", "Cmdlet"); ReadyPowerShell("Get-Date", "Cmdlet");
ReadyPowerShell("gci", "Alias"); ReadyPowerShell("%", "Alias");
ReadyPowerShell("Invoke-LocalThing", "Function");
ExternalWithHint("jq", "jqlang.jq"); ExternalWithHint("yq", "MikeFarah.yq");
ExternalWithHint("bat", "sharkdp.bat"); ExternalWithHint("fzf", "junegunn.fzf");
foreach (string token in new[] { "$payload", "$_", "function", "param", "&&", "|" })
    Assert(!byName.ContainsKey(token), $"PowerShell syntax was misidentified as a command: {token}");
foreach (var finding in findings)
    Console.WriteLine($"{finding.Command,-24} {finding.Status,-14} {finding.Detail} {finding.PackageId}");
Console.WriteLine("Command Medic regression tests passed.");

void ReadyPowerShell(string name, string kind)
{
    if (!byName.TryGetValue(name, out var finding)) throw new InvalidOperationException($"Command not extracted: {name}");
    Assert(finding.Availability == CommandAvailability.Available, $"{name} was not READY");
    Assert(finding.Detail.Contains($"PowerShell {kind}", StringComparison.OrdinalIgnoreCase), $"{name} kind mismatch: {finding.Detail}");
}
void ExternalWithHint(string name, string packageId)
{
    if (!byName.TryGetValue(name, out var finding)) throw new InvalidOperationException($"External command not extracted: {name}");
    Assert(!finding.Detail.StartsWith("PowerShell", StringComparison.OrdinalIgnoreCase), $"{name} incorrectly resolved as PowerShell");
    if (finding.Availability == CommandAvailability.Missing)
        Assert(string.Equals(finding.PackageId, packageId, StringComparison.OrdinalIgnoreCase), $"{name} package mismatch: {finding.PackageId}");
}
static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
