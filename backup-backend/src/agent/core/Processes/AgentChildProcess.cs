using System.Diagnostics;

namespace BackupPlatform.Agent.Core.Processes;

internal static class AgentChildProcess
{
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
        wrapped.ArgumentList.Add("--exec-unprivileged");
        wrapped.ArgumentList.Add(startInfo.FileName);
        foreach (var argument in startInfo.ArgumentList) wrapped.ArgumentList.Add(argument);
        foreach (var (name, value) in startInfo.Environment) wrapped.Environment[name] = value;
        return wrapped;
    }
}
