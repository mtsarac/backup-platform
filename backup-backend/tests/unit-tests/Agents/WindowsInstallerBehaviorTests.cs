using System.Diagnostics;
using System.Text.RegularExpressions;

namespace BackupPlatform.UnitTests.Agents;

/// <summary>A test that needs PowerShell 7 on the PATH. Without it the test is reported as skipped, never as passed.</summary>
public sealed class PowerShellFactAttribute : FactAttribute
{
    public PowerShellFactAttribute()
    {
        if (WindowsInstallerBehaviorTests.FindPowerShell() is null) Skip = "pwsh (PowerShell 7) is not on the PATH.";
    }
}

public sealed class PowerShellTheoryAttribute : TheoryAttribute
{
    public PowerShellTheoryAttribute()
    {
        if (WindowsInstallerBehaviorTests.FindPowerShell() is null) Skip = "pwsh (PowerShell 7) is not on the PATH.";
    }
}

/// <summary>
/// Runs the decision logic of install.ps1 (the pure functions that choose between install, rerun, upgrade and refusal, and merge the service environment)
/// in PowerShell. The Windows-only parts (service control, DPAPI) are proven on a Windows host, not here.
/// </summary>
public sealed class WindowsInstallerBehaviorTests
{
    internal static string? FindPowerShell() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(directory => Path.Combine(directory, OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh")).FirstOrDefault(File.Exists);

    private static string Script
    {
        get
        {
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                var candidate = Path.Combine(directory.FullName, "deploy", "windows", "install.ps1");
                if (File.Exists(candidate)) return candidate;
            }
            throw new FileNotFoundException("deploy/windows/install.ps1 was not found above " + AppContext.BaseDirectory);
        }
    }

    private static string Run(string body)
    {
        var harness = $$"""
            $errors = $null
            $ast = [Management.Automation.Language.Parser]::ParseFile('{{Script}}', [ref] $null, [ref] $errors)
            if ($errors) { throw ($errors | Out-String) }
            foreach ($function in $ast.FindAll({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] }, $false)) { Invoke-Expression $function.Extent.Text }
            {{body}}
            """;
        var start = new ProcessStartInfo(FindPowerShell()!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", harness }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error + output);
        return output.Trim();
    }

    [PowerShellTheory]
    [InlineData("", "1.0.0", "", "https://backup.example", "install")]
    [InlineData("1.0.0", "1.0.0", "https://backup.example/", "https://backup.example", "rerun")]
    [InlineData("1.0.0", "1.0.0", "", "https://backup.example", "rerun")]
    [InlineData("1.0.0", "1.0.1", "https://backup.example", "https://BACKUP.example/", "upgrade")]
    [InlineData("1.0.0", "1.0.1", "", "https://backup.example", "upgrade")]
    // A self-updated agent is never downgraded by an older package
    [InlineData("1.0.2", "1.0.0", "https://backup.example", "https://backup.example", "rerun")]
    // A different server fails whatever the versions are, before anything changes
    [InlineData("1.0.0", "1.0.1", "https://backup.example", "https://other.example", "wrong-server")]
    [InlineData("1.0.0", "1.0.0", "https://backup.example", "https://backup.example:8443", "wrong-server")]
    public void Install_plan_keeps_the_identity_upgrades_only_forward_and_refuses_a_different_server(string installed, string package, string installedServer, string requested, string expected) =>
        Assert.Equal(expected, Run($"Get-InstallPlan '{installed}' '{package}' '{installedServer}' '{requested}'"));

    [PowerShellFact]
    public void UpdateTrustPrefersExplicitThenSavedThenPackagedKeys()
    {
        Assert.Equal("explicit", Run("(Select-UpdateKeys @{ release = 'explicit' } @{ release = 'saved' } @{ release = 'packaged' }).release"));
        Assert.Equal("saved", Run("(Select-UpdateKeys @{} @{ release = 'saved' } @{ release = 'packaged' }).release"));
        Assert.Equal("packaged", Run("(Select-UpdateKeys @{} @{} @{ release = 'packaged' }).release"));
    }

    private static readonly string Good = new('a', 64);
    private static readonly string Other = new('b', 64);

    [PowerShellTheory]
    [InlineData("{G}  backup-agent-win-x64.zip\n{O}  install.ps1\n", "{G}")]
    [InlineData("{O}  install.ps1\r\n{G}  backup-agent-win-x64.zip\r\n", "{G}")]
    // Duplicate entries are ambiguous, a different file name, a single space, upper case or a short hash is not a checksum for this package
    [InlineData("{G}  backup-agent-win-x64.zip\n{O}  backup-agent-win-x64.zip\n", "")]
    [InlineData("{G}  xbackup-agent-win-x64.zip\n", "")]
    [InlineData("{G} backup-agent-win-x64.zip\n", "")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA  backup-agent-win-x64.zip\n", "")]
    [InlineData("abc  backup-agent-win-x64.zip\n", "")]
    [InlineData("", "")]
    public void Package_checksum_is_taken_only_from_one_exact_sha256sum_line(string list, string expected)
    {
        var text = list.Replace("{G}", Good).Replace("{O}", Other).Replace("\r", "`r").Replace("\n", "`n");
        Assert.Equal(expected.Replace("{G}", Good), Run($"Get-PackageChecksum \"{text}\" 'backup-agent-win-x64.zip'"));
    }

    [PowerShellFact]
    public void Service_environment_merge_keeps_operator_settings_and_replaces_managed_ones_regardless_of_case()
    {
        var merged = Run("""
            (Merge-ServiceEnvironment @('Features__windowsVss=true', 'AGENT_MTLS_CERTIFICATE_PATH=C:\old.pfx', 'Agent__Backup__FileSources__data__RootDirectory=D:\data') @('agent_mtls_certificate_path=C:\new.pfx', 'Agent__Updates__SettingsFile=C:\s.json')) -join '|'
            """);

        Assert.Equal(@"Features__windowsVss=true|Agent__Backup__FileSources__data__RootDirectory=D:\data|agent_mtls_certificate_path=C:\new.pfx|Agent__Updates__SettingsFile=C:\s.json", merged);
    }

    [PowerShellTheory]
    [InlineData("", @"BackupAgent|BackupAgentUpdate|C:\Program Files\BackupAgent|C:\ProgramData\BackupAgent|C:\ProgramData\BackupAgentData")]
    [InlineData("tenant-b", @"BackupAgent-tenant-b|BackupAgentUpdate-tenant-b|C:\Program Files\BackupAgent-tenant-b|C:\ProgramData\BackupAgent-tenant-b|C:\ProgramData\BackupAgentData-tenant-b")]
    public void A_named_instance_gets_its_own_service_task_and_directories_and_the_default_keeps_the_existing_ones(string instance, string expected) =>
        Assert.Equal(expected, Run($"$n = Get-AgentNames '{instance}' 'C:\\Program Files' 'C:\\ProgramData'; @($n.Service, $n.Task, $n.Install, $n.Store, $n.Data) -join '|'"));

    [PowerShellTheory]
    [InlineData("Tenant")]
    [InlineData("-b")]
    [InlineData("a b")]
    [InlineData("..")]
    [InlineData("abcdefghijklmnopq")]
    public void An_unsafe_instance_name_is_refused(string instance) =>
        Assert.Equal("refused", Run($"try {{ $null = Get-AgentNames '{instance}' 'C:\\Program Files' 'C:\\ProgramData'; 'accepted' }} catch {{ 'refused' }}"));

    [PowerShellFact]
    public void Installer_parses_accepts_the_wizard_and_service_parameters_and_stays_ascii_for_Windows_PowerShell()
    {
        var parameters = Run($$"""
            $errors = $null
            $ast = [Management.Automation.Language.Parser]::ParseFile('{{Script}}', [ref] $null, [ref] $errors)
            if ($errors) { throw ($errors | Out-String) }
            ($ast.ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath }) -join ','
            """).Split(',');

        // The setup wizard and the host enroll command call it with these names
        foreach (var name in new[] { "Server", "Token", "AgentName", "NonInteractive", "NoPrompt", "ReplaceExisting", "Language", "Sha256", "BinaryDirectory", "BackendUri", "EnrollmentToken", "StoreDirectory", "EnableVss", "Instance" })
            Assert.Contains(name, parameters);
        Assert.DoesNotMatch(@"[^\x00-\x7F]", File.ReadAllText(Script).TrimStart('\uFEFF'));
    }
}
