using System.Text.RegularExpressions;

namespace BackupPlatform.Agent.Host;

internal static partial class AgentInstance
{
    internal static string WindowsServiceName(string? instance) => "BackupAgent" + Suffix(instance);

    internal static string WindowsServiceAccount(string? instance) => "NT SERVICE\\" + WindowsServiceName(instance);

    internal static string WindowsUpdateTaskName(string? instance) => "BackupAgentUpdate" + Suffix(instance);

    internal static string Suffix(string? instance)
    {
        if (string.IsNullOrEmpty(instance)) return "";
        if (!Pattern().IsMatch(instance)) throw new InvalidDataException("Invalid agent instance name.");
        return "-" + instance;
    }

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{0,15}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
