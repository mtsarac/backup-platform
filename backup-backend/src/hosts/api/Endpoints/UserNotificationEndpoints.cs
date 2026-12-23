using System.Security.Cryptography;
using System.Text;
using BackupPlatform.Api.Push;
using BackupPlatform.Application.Identity;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Identity;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Api.Endpoints;

public static class UserNotificationEndpoints
{
    public static IEndpointRouteBuilder MapUserNotificationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var inbox = endpoints.MapGroup("/api/notifications/in-app").RequireAuthorization();
        inbox.MapGet("", ListAsync).Produces<InAppNotificationMessage[]>();
        inbox.MapPost("/{id:guid}/read", ReadAsync);
        inbox.MapPost("/{id:guid}/recognize", RecognizeAsync);
        return endpoints;
    }

    private static async Task<IResult> ListAsync(ICurrentUser currentUser, IUserAccessStore userAccessStore, ICentralAuthorizationService authorization,
        DbContextOptions<PlatformDbContext> options, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId!;
        await using var context = PlatformOperationsDbContext.CreateForUser(options, userId);
        var rows = await (from item in context.UserNotifications.AsNoTracking()
            join notificationEvent in context.NotificationEvents.AsNoTracking() on item.EventId equals notificationEvent.Id
            where item.UserId == userId
            orderby notificationEvent.OccurredAt descending, item.Id
            select new
            {
                item.Id, item.EventId, notificationEvent.Type, notificationEvent.SubjectName, notificationEvent.OccurredAt, item.ReadAt, item.RecognizedAt,
                notificationEvent.TenantId, notificationEvent.SubjectKind, notificationEvent.SubjectId, notificationEvent.Severity, notificationEvent.Phase, notificationEvent.Facts
            }).ToListAsync(cancellationToken);
        var platformAdmin = await authorization.IsPlatformAdminAsync(userId, cancellationToken);
        var memberships = (await userAccessStore.ListTenantsAsync(userId, cancellationToken)).Select(access => access.TenantId).ToHashSet();
        return Results.Ok(rows
            .Where(row => row.TenantId is null || platformAdmin || memberships.Contains(row.TenantId))
            .Select(row => new InAppNotificationMessage(row.Id, row.EventId, row.Type, row.SubjectName, row.OccurredAt, row.ReadAt, row.RecognizedAt,
                row.TenantId?.Value, row.SubjectKind, row.SubjectId, row.Severity.ToString().ToLowerInvariant(), row.Phase.ToString().ToLowerInvariant(), row.Facts)));
    }

    private static async Task<IResult> ReadAsync(Guid id, ICurrentUser currentUser, IUserAccessStore userAccessStore, ICentralAuthorizationService authorization,
        DbContextOptions<PlatformDbContext> options, TimeProvider time, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId!;
        await using var context = PlatformOperationsDbContext.CreateForUser(options, userId);
        var row = await context.UserNotifications.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id && item.UserId == userId, cancellationToken);
        if (row is null) return Results.NotFound();
        if (row.TenantId is { } tenantId && !await authorization.IsPlatformAdminAsync(userId, cancellationToken)
            && !(await userAccessStore.ListTenantsAsync(userId, cancellationToken)).Any(access => access.TenantId == tenantId))
            return Results.NotFound();
        await context.UserNotifications.Where(item => item.Id == id && item.UserId == userId && item.ReadAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.ReadAt, time.GetUtcNow()), cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> RecognizeAsync(Guid id, ICurrentUser currentUser, DbContextOptions<PlatformDbContext> options, TimeProvider time, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var userId = currentUser.UserId!;
        var notificationEvent = await (from item in context.VisibleUserNotifications(userId).AsNoTracking()
            join joined in context.NotificationEvents.AsNoTracking() on item.EventId equals joined.Id
            where item.UserId == userId && item.Id == id
            select new { joined.Type, joined.Facts }).SingleOrDefaultAsync(cancellationToken);
        if (notificationEvent is null) return Results.NotFound();
        if (notificationEvent.Type != NotificationEventTypes.SecuritySuspiciousLogin) return Results.BadRequest();
        var facts = notificationEvent.Facts;
        var ip = facts.TryGetValue("ipAddress", out var factIp) ? factIp : null;
        var deviceHash = facts.TryGetValue("deviceHash", out var factHash) ? factHash
            : facts.TryGetValue("device", out var factDevice) ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(factDevice))) : null;
        if (string.IsNullOrWhiteSpace(ip) || string.IsNullOrWhiteSpace(deviceHash)) return Results.BadRequest();
        var now = time.GetUtcNow();
        var decided = await context.UserNotifications
            .Where(row => row.Id == id && row.UserId == userId && row.RecognizedAt == null)
            .ExecuteUpdateAsync(set => set
                .SetProperty(row => row.RecognizedAt, now)
                .SetProperty(row => row.ReadAt, row => row.ReadAt ?? now), cancellationToken);
        if (decided == 0) return Results.NoContent();
        if (await context.KnownSignIns.AnyAsync(row => row.UserId == userId && row.DeviceHash == deviceHash && row.IpAddress == ip, cancellationToken))
            await context.KnownSignIns.Where(row => row.UserId == userId && row.DeviceHash == deviceHash && row.IpAddress == ip)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.LastSeenAt, now), cancellationToken);
        else context.KnownSignIns.Add(new KnownSignIn(userId, deviceHash, ip, now));
        context.RecordAudit(AuditEvent.Record(now, userId, AuditActorKind.User, AuditActions.SignInRecognized, null,
            "user", userId.ToString(), new Dictionary<string, object?> { ["result"] = "recognized" }));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.NoContent();
    }
}
