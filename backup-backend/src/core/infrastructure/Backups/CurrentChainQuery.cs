using System.Linq.Expressions;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Infrastructure.Backups;

internal static class CurrentChainQuery
{
    public static readonly Expression<Func<BackupChain, bool>> IsActive =
        chain => chain.AdmissionState == BackupChainAdmissionState.Active;

    public static bool AppliesTo(BackupJob job) =>
        job.Configuration.Engine == DatabaseEngines.MsSql && !job.Configuration.CopyOnly;

    public static Expression<Func<BackupChain, bool>> Matches(TenantId tenantId, Guid jobId, string database) =>
        chain => chain.TenantId == tenantId && chain.JobId == jobId && chain.DatabaseName.ToLower() == database.ToLower();
}
