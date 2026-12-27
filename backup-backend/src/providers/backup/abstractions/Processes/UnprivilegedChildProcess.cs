using System.Diagnostics;

namespace BackupPlatform.BackupProviders.Abstractions.Processes;

public static class UnprivilegedChildProcess
{
    public const int ExecNotFound = 127;
    public const int ExecAccessDenied = 126;
    public const string ExecEnvironmentKey = "BACKUP_AGENT_UNPRIVILEGED_EXEC";
    public static ProcessStartInfo Wrap(ProcessStartInfo startInfo)
    {
        if (OperatingSystem.IsWindows() || Path.GetFileName(Environment.ProcessPath) is not "BackupPlatform.Agent.Host") return startInfo;
        var host = Environment.ProcessPath ?? throw new InvalidOperationException("The agent host path is unavailable.");
        var wrapped = new ProcessStartInfo(host)
        {
            UseShellExecute = false,
            RedirectStandardInput = startInfo.RedirectStandardInput,
            RedirectStandardOutput = startInfo.RedirectStandardOutput,
            RedirectStandardError = startInfo.RedirectStandardError,
            StandardInputEncoding = startInfo.StandardInputEncoding,
            StandardOutputEncoding = startInfo.StandardOutputEncoding,
            StandardErrorEncoding = startInfo.StandardErrorEncoding,
            WorkingDirectory = startInfo.WorkingDirectory,
            CreateNoWindow = startInfo.CreateNoWindow,
        };
        foreach (var argument in startInfo.ArgumentList) wrapped.ArgumentList.Add(argument);
        foreach (var (name, value) in startInfo.Environment) wrapped.Environment[name] = value;
        wrapped.Environment[ExecEnvironmentKey] = "1";
        return wrapped;
    }
}
