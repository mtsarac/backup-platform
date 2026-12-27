using BackupPlatform.BackupProviders.MSSQL.Capabilities;
using BackupPlatform.BackupProviders.PostgreSql;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Discovery;
using BackupPlatform.Contracts.Downloads;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.Contracts.Backups;

namespace BackupPlatform.Agent.Host;

public sealed class AgentCapabilityCatalog
{
    private const string ScopeKey = "scope";
    private const string AgentScope = "agent";

    public AgentCapabilityCatalog(IEnumerable<AgentCapabilityReport> capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        Capabilities = capabilities.ToList();
        Revision = AgentCapabilityRevision.Compute(Capabilities);
    }

    public IReadOnlyList<AgentCapabilityReport> Capabilities { get; }

    public string Revision { get; }

    public static AgentCapabilityCatalog CreateDefault() => Create(sqlServer: true);

    public static AgentCapabilityCatalog Create(bool sqlServer, bool centralUpload = false, string? readyRestorePath = null)
    {
        Func<string, AgentCapabilityReport> sql = sqlServer ? Supported : Unsupported;
        return new(
    [
        sql(SqlServerCapabilityIds.FullBackup.Value),
        sql(SqlServerCapabilityIds.BackupChecksum.Value),
        sql(SqlServerCapabilityIds.BackupCompression.Value),
        sql(SqlServerCapabilityIds.CopyOnly.Value),
        sql(SqlServerCapabilityIds.RestoreVerifyOnly.Value),
        sql(SqlServerCapabilityIds.RestoreDatabase.Value),
        Supported(RestoreTaskTypes.PrecheckCapability),
        Supported(RestoreTaskTypes.DiscoveryCapability),
        sql(RestoreTaskTypes.MssqlVerificationCapability),
        Supported(RestoreTaskTypes.PostgresVerificationCapability),
        Supported("file-system.backup.full"),
        Supported("file-system.restore.full", readyRestorePath is { Length: > 0 } ? new Dictionary<string, string>
        {
            ["readyRestoreRelativeDirectory"] = "@ready-restore",
            ["readyRestorePath"] = readyRestorePath
        } : null),
        Supported("file-system.restore.precheck"),
        Supported("file-system.restore.discovery"),
        Supported(PostgreSqlCapabilityIds.FullBackup.Value),
        Supported(PostgreSqlCapabilityIds.BackupChecksum.Value),
        Supported(PostgreSqlCapabilityIds.BackupCompression.Value),
        Supported(PostgreSqlCapabilityIds.CopyOnly.Value),
        Supported(PostgreSqlCapabilityIds.RestoreFull.Value),
        Supported(PostgreSqlCapabilityIds.RestorePrecheck.Value),
        Supported(PostgreSqlCapabilityIds.RestoreDiscovery.Value),
        Supported(PostgreSqlCapabilityIds.RestoreVerify.Value),
        Unsupported(PostgreSqlCapabilityIds.DifferentialBackup.Value),
        Unsupported(PostgreSqlCapabilityIds.IncrementalBackup.Value),
        Unsupported(PostgreSqlCapabilityIds.WalArchiving.Value),
        Supported(DownloadTaskTypes.Capability),
        Supported(TaskStorageProtocol.DirectCapability),
        Supported(ReplicaLifecycleProtocol.Capability),
        Supported("storage.s3"),
        Supported("storage.smb"),
        Supported("backup.three-two-one"),
        Supported(BackupTaskProtocol.MultiDestinationCapability),
        Supported(BackupTaskProtocol.QuotaBoundedUploadCapability),
        Supported(BackupTaskProtocol.QuotaDecisionCapability),
        .. centralUpload ? (AgentCapabilityReport[])[Supported(BackupTaskProtocol.CentralUploadCapability)] : [],
        Supported(BackupTaskProtocol.UploadBandwidthLimitCapability),
        Supported(DiscoveryProtocol.Capability),
        Supported(BackupPlatform.Contracts.Storage.CapacityProbeProtocol.Capability),
        Supported(BackupPlatform.Contracts.Files.FileBrowseProtocol.Capability),
        Supported(BackupPlatform.Contracts.Files.FileBrowseProtocol.CreateDirectoryCapability),
        sql(SqlServerCapabilityIds.DifferentialBackup.Value),
        sql(SqlServerCapabilityIds.LogBackup.Value)
    ]);
    }

    private static AgentCapabilityReport Supported(string identifier) => Supported(identifier, null);

    private static AgentCapabilityReport Supported(string identifier, IReadOnlyDictionary<string, string>? extraMetadata)
    {
        var metadata = new Dictionary<string, string> { [ScopeKey] = AgentScope };
        if (extraMetadata is not null)
            foreach (var pair in extraMetadata) metadata[pair.Key] = pair.Value;
        return new()
        {
            Identifier = identifier,
            Support = AgentCapabilitySupportNames.Supported,
            Metadata = metadata
        };
    }

    private static AgentCapabilityReport Unsupported(string identifier) => new()
    {
        Identifier = identifier,
        Support = AgentCapabilitySupportNames.Unsupported
    };
}
