using BackupPlatform.BackupProviders.Abstractions.Database;

namespace BackupPlatform.Agent.Host;

internal static class SqlServerEligibility
{
    public static bool IsEligible(AgentBackupStagingOptions? staging, bool windows, Func<string, bool> isWritableDirectory)
    {
        if (windows) return true;
        return staging is { Mapping: StagingMappingKind.Mapped, AgentDirectory: { } agentDirectory }
            && AgentBackupOptionsValidation.TryCreateStaging(staging, out _)
            && isWritableDirectory(agentDirectory);
    }

    public static bool IsWritableDirectory(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return false;
            var probe = Path.Combine(path, ".bp-capability-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
    }
}
