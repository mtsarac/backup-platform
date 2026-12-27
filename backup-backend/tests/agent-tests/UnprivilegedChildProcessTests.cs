using System.Diagnostics;
using BackupPlatform.BackupProviders.Abstractions.Processes;

namespace BackupPlatform.AgentTests;

public sealed class UnprivilegedChildProcessTests
{
    private static string HostPath => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
        "src", "hosts", "agent", "bin", "Release", "net10.0", "BackupPlatform.Agent.Host"));

    [LinuxFact]
    public async Task Agent_host_reports_a_missing_program_without_an_unhandled_exception()
    {
        Assert.True(File.Exists(HostPath), HostPath);
        var start = new ProcessStartInfo(HostPath) { UseShellExecute = false, RedirectStandardError = true };
        start.ArgumentList.Add("--exec-unprivileged");
        start.ArgumentList.Add("/nonexistent-backup-tool");
        using var process = Process.Start(start)!;
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal(UnprivilegedChildProcess.ExecNotFound, process.ExitCode);
        Assert.DoesNotContain("Unhandled exception", error);
        Assert.Contains("not found", error);
    }

    [LinuxFact]
    public async Task Agent_host_replaces_itself_with_the_child_program_and_keeps_the_exit_code()
    {
        var start = new ProcessStartInfo(HostPath) { UseShellExecute = false, RedirectStandardError = true };
        start.Environment[UnprivilegedChildProcess.ExecEnvironmentKey] = "1";
        start.ArgumentList.Add("--exec-unprivileged");
        start.ArgumentList.Add("/bin/sh");
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("test \"$BACKUP_AGENT_UNPRIVILEGED_EXEC\" = 1 && exit 42");
        using var process = Process.Start(start)!;
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal(42, process.ExitCode);
    }

    [LinuxFact]
    public void Installed_unit_disables_diagnostics_and_open_by_handle_at()
    {
        var unit = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "deploy", "linux", "backup-platform-agent.service"));
        var text = File.ReadAllText(unit);
        Assert.Contains("Environment=DOTNET_EnableDiagnostics=0", text);
        Assert.Contains("SystemCallFilter=~open_by_handle_at", text);
        Assert.Contains("AmbientCapabilities=CAP_DAC_READ_SEARCH", text);
        Assert.Contains("CapabilityBoundingSet=CAP_DAC_READ_SEARCH", text);
        Assert.Contains("ProtectSystem=strict", text);
        Assert.Contains("ProtectHome=read-only", text);
        Assert.Contains("NoNewPrivileges=true", text);
    }
}
