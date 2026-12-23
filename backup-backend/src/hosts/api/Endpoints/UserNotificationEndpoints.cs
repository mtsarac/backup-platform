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

    private sealed record InboxRow(Guid Id, Guid EventId, DateTimeOffset? ReadAt, DateTimeOffset? RecognizedAt);

    private static async Task<IResult> ListAsync(ICurrentUser currentUser, IUserAccessStore userAccessStore, ICentralAuthorizationService authorization,
        DbContextOptions<PlatformDbContext> options, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId!;
        List<InboxRow> mine;
        await using (var context = PlatformOperationsDbContext.CreateForUser(options, userId))
        {
            mine = await context.UserNotifications.AsNoTracking()
                .Where(item => item.UserId == userId)
                .Select(item => new InboxRow(item.Id, item.EventId, item.ReadAt, item.RecognizedAt))
                .ToListAsync(cancellationToken);
        }
        if (mine.Count == 0) return Results.Ok(Array.Empty<InAppNotificationMessage>());
        var platformAdmin = await authorization.IsPlatformAdminAsync(userId, cancellationToken);
        var memberships = (await userAccessStore.ListTenantsAsync(userId, cancellationToken)).Select(access => access.TenantId).ToHashSet();

        var eventIds = mine.Select(row => row.EventId).Distinct().ToArray();
        await using var events = PlatformOperationsDbContext.Create(options);
        var details = await events.NotificationEvents.AsNoTracking()
            .Where(notificationEvent => eventIds.Contains(notificationEvent.Id))
            .Select(notificationEvent => new
            {
                notificationEvent.Id, notificationEvent.Type, notificationEvent.SubjectName, notificationEvent.OccurredAt, notificationEvent.TenantId,
                notificationEvent.SubjectKind, notificationEvent.SubjectId, notificationEvent.Severity, notificationEvent.Phase, notificationEvent.Facts
            })
            .ToDictionaryAsync(notificationEvent => notificationEvent.Id, cancellationToken);

        var rows = mine
            .Where(row => details.TryGetValue(row.EventId, out var detail)
                && (detail.TenantId is null || platformAdmin || memberships.Contains(detail.TenantId)))
            .Select(row => (Row: row, Event: details[row.EventId]))
            .OrderByDescending(entry => entry.Event.OccurredAt).ThenBy(entry => entry.Row.Id)
            .Select(entry => new InAppNotificationMessage(entry.Row.Id, entry.Row.EventId, entry.Event.Type, entry.Event.SubjectName, entry.Event.OccurredAt,
                entry.Row.ReadAt, entry.Row.RecognizedAt, entry.Event.TenantId?.Value, entry.Event.SubjectKind, entry.Event.SubjectId,
                entry.Event.Severity.ToString().ToLowerInvariant(), entry.Event.Phase.ToString().ToLowerInvariant(), entry.Event.Facts));
        return Results.Ok(rows);
    }

    private static async Task<IResult> ReadAsync(Guid id, ICurrentUser currentUser, DbContextOptions<PlatformDbContext> options, TimeProvider time, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.CreateForUser(options, currentUser.UserId!);
        var userId = currentUser.UserId!;
        var query = context.UserNotifications.Where(item => item.Id == id && item.UserId == userId);
        var updated = await query.Where(item => item.ReadAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.ReadAt, time.GetUtcNow()), cancellationToken);
        return updated != 0 || await query.AnyAsync(cancellationToken) ? Results.NoContent() : Results.NotFound();
    }

    private static async Task<IResult> RecognizeAsync(Guid id, ICurrentUser currentUser, DbContextOptions<PlatformDbContext> options, TimeProvider time, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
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
        return Results.NoContent();
    }
}
