using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Discovery;

namespace BackupPlatform.Application.Discovery;

public static class DiscoveryJobMatcher
{
    private static readonly HashSet<string> LoopbackHosts = new(StringComparer.OrdinalIgnoreCase) { "localhost", "127.0.0.1", "::1", "[::1]", "." };

    public static bool Covers(BackupConfiguration configuration, DiscoveredInstance instance, string databaseName) =>
        configuration.Engine == instance.Engine
        && (configuration.Port ?? DefaultPort(configuration.Engine)) == instance.Port
        && LoopbackHosts.Contains(configuration.Host) && LoopbackHosts.Contains(instance.Host)
        && string.Equals(configuration.Database, databaseName, instance.Engine == DatabaseEngines.MsSql ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static int DefaultPort(string engine) => engine == DatabaseEngines.MsSql ? 1433 : 5432;
}
