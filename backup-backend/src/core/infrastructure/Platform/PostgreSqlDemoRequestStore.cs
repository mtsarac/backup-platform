using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Infrastructure.Notifications;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Platform;

public sealed class PostgreSqlDemoRequestStore(DbContextOptions<PlatformDbContext> options) : IDemoRequestStore
{
    public async Task AddAsync(DemoRequest request, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        context.DemoRequests.Add(request);
        var notice = new NotificationEvent(
            Guid.NewGuid(), null, NotificationEventTypes.DemoRequestCreated, NotificationPhase.Raised, NotificationSeverity.Info,
            new NotificationSubject("demo_request", request.Id, request.Company), null, $"{NotificationEventTypes.DemoRequestCreated}:{request.Id:N}",
            request.CreatedAt, request.CreatedAt);
        await UserNotificationWriter.RecordAsync(context, notice, [], platformAdmins: true, tenantAdmins: false, except: null, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DemoRequest>> ListAsync(CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.DemoRequests.AsNoTracking().OrderByDescending(request => request.CreatedAt).ThenBy(request => request.Id).ToListAsync(cancellationToken);
    }

    public async Task<bool> GetEmailOptInAsync(UserId userId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.DemoRequestEmailOptIns.AnyAsync(optIn => optIn.UserId == userId, cancellationToken);
    }

    public async Task SetEmailOptInAsync(UserId userId, bool enabled, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        if (!enabled)
        {
            await context.DemoRequestEmailOptIns.Where(optIn => optIn.UserId == userId).ExecuteDeleteAsync(cancellationToken);
            return;
        }
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO demo_request_email_optins (\"UserId\", \"CreatedAt\") VALUES ({userId.Value}, {now}) ON CONFLICT (\"UserId\") DO NOTHING", cancellationToken);
    }
}
