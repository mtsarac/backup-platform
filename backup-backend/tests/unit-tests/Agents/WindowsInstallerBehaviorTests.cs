using System.Diagnostics;
using System.Text.RegularExpressions;

namespace BackupPlatform.UnitTests.Agents;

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

        foreach (var name in new[] { "Server", "Token", "AgentName", "NonInteractive", "NoPrompt", "ReplaceExisting", "Language", "Sha256", "BinaryDirectory", "BackendUri", "EnrollmentToken", "StoreDirectory", "EnableVss", "Instance" })
            Assert.Contains(name, parameters);
        Assert.DoesNotMatch(@"[^\x00-\x7F]", File.ReadAllText(Script).TrimStart('\uFEFF'));
    }
    [PowerShellFact]
    public void Write_roots_refuse_drive_roots_system_trees_agent_folders_and_reparse_parents()
    {
        var root = Path.Combine(Path.GetTempPath(), "bp-writeroot-" + Guid.NewGuid().ToString("N")[..8]);
        var windows = Path.Combine(root, "Windows");
        var system32 = Path.Combine(windows, "System32");
        var programFiles = Path.Combine(root, "Program Files");
        var agent = Path.Combine(programFiles, "BackupAgent");
        var named = Path.Combine(programFiles, "BackupAgent-tenant");
        var allowed = Path.Combine(root, "data");
        var junction = Path.Combine(root, "link");
        Directory.CreateDirectory(system32);
        Directory.CreateDirectory(agent);
        Directory.CreateDirectory(named);
        Directory.CreateDirectory(allowed);
        Directory.CreateSymbolicLink(junction, allowed);
        try
        {
            var actual = Run($$"""
                $Language = 'en'
                $env:WINDIR = '{{windows}}'
                $env:ProgramFiles = '{{programFiles}}'
                function Test-Root([string] $candidate) { try { $null = Assert-WriteRoot $candidate; 'accepted' } catch { 'refused' } }
                @(
                    (Test-Root ([IO.Path]::GetPathRoot('{{root}}')))
                    (Test-Root '{{system32}}')
                    (Test-Root '{{agent}}')
                    (Test-Root '{{named}}')
                    (Test-Root (Join-Path '{{junction}}' 'child'))
                    (Test-Root '{{allowed}}')
                ) -join '|'
                """);
            Assert.Equal("refused|refused|refused|refused|refused|accepted", actual);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
