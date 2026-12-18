using BackupPlatform.Contracts.Backups;

namespace BackupPlatform.IntegrationTests;

internal static class BackupTestDestinations
{
    public static BackupDestinationContract Local(bool primary = true, string location = "Agent", Guid? connectionId = null) =>
        new() { StorageProvider = "local", StorageConnectionId = connectionId, StorageExecutionLocation = location, IsPrimary = primary };

    public static BackupDestinationContract Central(Guid? connectionId = null, bool primary = true) =>
        new() { StorageProvider = "central", StorageConnectionId = connectionId, StorageExecutionLocation = "Backend", IsPrimary = primary };

    public static BackupDestinationContract Relayed(string provider, Guid connectionId, bool primary = false) =>
        new() { StorageProvider = provider, StorageConnectionId = connectionId, StorageExecutionLocation = "Backend", IsPrimary = primary };

    public static BackupDestinationContract Direct(string provider, Guid connectionId, bool primary = false) =>
        new() { StorageProvider = provider, StorageConnectionId = connectionId, StorageExecutionLocation = "Backend", IsPrimary = primary, Direct = true };

    public static IReadOnlyList<BackupDestinationContract> LocalAgent => [Local()];

    public static IReadOnlyList<BackupDestinationContract> LocalBackend => [Local(location: "Backend")];
}
