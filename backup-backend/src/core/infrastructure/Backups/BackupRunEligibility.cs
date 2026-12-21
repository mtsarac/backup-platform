using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

internal static class BackupRunEligibility
{
    private const string SnapshotReasonCode = "database-snapshot";

    public static Task<BackupRunAdmissionDecision> DecideForManualRunAsync(
        PlatformDbContext context, BackupJob job, string backupType, CancellationToken cancellationToken) =>
        DecideAsync(context, job, backupType, scheduled: false, cancellationToken);

    public static Task<BackupRunAdmissionDecision> DecideForScheduledOccurrenceAsync(
        PlatformDbContext context, BackupJob job, string backupType, CancellationToken cancellationToken) =>
        DecideAsync(context, job, backupType, scheduled: true, cancellationToken);

    private static async Task<BackupRunAdmissionDecision> DecideAsync(
        PlatformDbContext context, BackupJob job, string backupType, bool scheduled, CancellationToken cancellationToken)
    {
        var chain = await ActiveChainAsync(context, job, cancellationToken);
        var facts = new BackupRunAdmissionFacts
        {
            Engine = job.Configuration.Engine,
            SourceDatabase = job.Configuration.Database,
            IsSnapshot = await IsSnapshotAsync(context, job, cancellationToken),
            BackupType = backupType,
            CopyOnly = job.Configuration.CopyOnly,
            PlanEnablesChain = job.IsChainEnabled,
            AnotherChainJob = job.IsChainEnabled && await AnotherChainJobAsync(context, job, cancellationToken),
            AnchorRecoveryModel = chain is null ? null : await context.BackupArtifacts.AsNoTracking()
                .Where(artifact => artifact.TenantId == job.TenantId && artifact.Id == chain.AnchorArtifactId)
                .Select(artifact => artifact.RecoveryModel).SingleOrDefaultAsync(cancellationToken),
            AgentSupportsType = await AgentSupportsAsync(context, job, backupType, cancellationToken),
            HasActiveChain = chain is not null
        };
        return scheduled ? BackupRunAdmission.DecideForScheduledOccurrence(facts) : BackupRunAdmission.DecideForManualRun(facts);
    }

    public static Task<BackupChain?> ActiveChainAsync(PlatformDbContext context, BackupJob job, CancellationToken cancellationToken) =>
        context.BackupChains.AsNoTracking()
            .Where(chain => chain.TenantId == job.TenantId && chain.JobId == job.Id
                && chain.DatabaseName.ToLower() == job.Configuration.Database.ToLower()
                && chain.AdmissionState == BackupChainAdmissionState.Active)
            .OrderByDescending(chain => chain.CreatedAt).ThenByDescending(chain => chain.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public static async Task<bool> AnotherChainJobAsync(PlatformDbContext context, BackupJob job, CancellationToken cancellationToken)
    {
        var others = await context.BackupJobs.AsNoTracking()
            .Where(other => other.TenantId == job.TenantId && other.AgentId == job.AgentId && other.Id != job.Id && other.ArchivedAt == null)
            .ToListAsync(cancellationToken);
        return others.Any(other => other.IsChainEnabled
            && string.Equals(other.Configuration.Database, job.Configuration.Database, StringComparison.OrdinalIgnoreCase));
    }

    private static Task<bool> IsSnapshotAsync(PlatformDbContext context, BackupJob job, CancellationToken cancellationToken) =>
        (from database in context.DiscoveredDatabases.AsNoTracking()
         join instance in context.DiscoveredInstances.AsNoTracking() on database.InstanceId equals instance.Id
         where database.TenantId == job.TenantId && instance.TenantId == job.TenantId && instance.AgentId == job.AgentId
             && database.Name == job.Configuration.Database && database.FullBackupReasonCode == SnapshotReasonCode
         select database.Id).AnyAsync(cancellationToken);

    private static async Task<bool> AgentSupportsAsync(PlatformDbContext context, BackupJob job, string backupType, CancellationToken cancellationToken)
    {
        var identifier = CapabilityFor(job.Configuration.Engine, backupType);
        return identifier is not null && await context.AgentCapabilities.AsNoTracking().AnyAsync(record =>
            record.TenantId == job.TenantId && record.AgentId == job.AgentId && record.Identifier == identifier
            && record.Support == CapabilitySupport.Supported, cancellationToken);
    }

    private static string? CapabilityFor(string engine, string backupType) =>
        (engine, backupType) switch
        {
            (DatabaseEngines.MsSql, BackupTypes.Full) => "mssql.backup.full",
            (DatabaseEngines.MsSql, BackupTypes.Differential) => "mssql.backup.differential",
            (DatabaseEngines.MsSql, BackupTypes.TransactionLog) => "mssql.backup.log",
            (DatabaseEngines.PostgreSql, BackupTypes.Full) => "postgres.backup.full",
            (DatabaseEngines.FileSystem, BackupTypes.Full) => "file-system.backup.full",
            _ => null
        };
}
