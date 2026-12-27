using System.Diagnostics;

namespace BackupPlatform.BackupProviders.Abstractions.Processes;

public static class UnprivilegedChildProcess
{
    public const int ExecNotFound = 127;
    public const int ExecAccessDenied = 126;
    public const string ExecEnvironmentKey = "BACKUP_AGENT_UNPRIVILEGED_EXEC";
    public static ProcessStartInfo Wrap(ProcessStartInfo startInfo) => Wrap(startInfo, Environment.ProcessPath);

    public static ProcessStartInfo Wrap(ProcessStartInfo startInfo, string? hostPath)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        if (OperatingSystem.IsWindows() || string.IsNullOrEmpty(hostPath) || Path.GetFileName(hostPath) is not "BackupPlatform.Agent.Host")
            return startInfo;
        var wrapped = new ProcessStartInfo(hostPath)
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
        wrapped.ArgumentList.Add("--exec-unprivileged");
        wrapped.ArgumentList.Add(startInfo.FileName);
        foreach (var argument in startInfo.ArgumentList) wrapped.ArgumentList.Add(argument);
        wrapped.Environment.Clear();
        foreach (var (name, value) in startInfo.Environment) wrapped.Environment[name] = value;
        wrapped.Environment[ExecEnvironmentKey] = "1";
        return wrapped;
    }
}
