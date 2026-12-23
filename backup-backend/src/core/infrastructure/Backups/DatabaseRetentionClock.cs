using BackupPlatform.Application.Backups;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

public sealed class DatabaseRetentionClock(DbContextOptions<PlatformDbContext> options) : IRetentionClock
{
    public DateTimeOffset Resolve(DateTimeOffset databaseNow, DateTimeOffset callerNow) => databaseNow;

    public async Task<DateTimeOffset> NowAsync(DateTimeOffset callerNow, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.Database.SqlQuery<DateTimeOffset>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync(cancellationToken);
    }
}
