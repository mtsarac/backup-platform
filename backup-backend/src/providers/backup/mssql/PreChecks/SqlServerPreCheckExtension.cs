using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL.Discovery;

namespace BackupPlatform.BackupProviders.MSSQL.PreChecks;

public sealed record SqlServerPreCheckContext(
    FullBackupPreCheckRequest Request,
    SqlServerInstanceInfo Instance,
    SqlServerDatabaseInfo Database);

public interface ISqlServerPreCheckExtension
{
    Task<IReadOnlyList<BackupPreCheckItem>> CheckAsync(SqlServerPreCheckContext context, CancellationToken cancellationToken);
}
