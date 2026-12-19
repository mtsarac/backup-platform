using BackupPlatform.Application.Observability;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Api.Observability;

public sealed class HeartbeatAgeGauges(IServiceScopeFactory scopes, TimeProvider time, ILogger<HeartbeatAgeGauges> log)
{
    public void Register(PlatformMetrics metrics) => metrics.ObserveHeartbeatAge(Snapshot);

    private HeartbeatAgeSnapshot Snapshot()
    {
        try
        {
            using var scope = scopes.CreateScope();
            var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<PlatformDbContext>>();
            using var context = PlatformOperationsDbContext.Create(options);
            var now = time.GetUtcNow();
            var row = context.AgentConnectivity.AsNoTracking()
                .Where(record => record.LastHeartbeatAt != null)
                .GroupBy(_ => 1)
                .Select(group => new
                {
                    WithinMinute = group.Sum(record => record.LastHeartbeatAt >= now.AddMinutes(-1) ? 1 : 0),
                    WithinFiveMinutes = group.Sum(record => record.LastHeartbeatAt >= now.AddMinutes(-5) ? 1 : 0),
                    WithinFifteenMinutes = group.Sum(record => record.LastHeartbeatAt >= now.AddMinutes(-15) ? 1 : 0),
                    WithinHour = group.Sum(record => record.LastHeartbeatAt >= now.AddHours(-1) ? 1 : 0),
                    Total = group.Count(),
                    Oldest = group.Min(record => record.LastHeartbeatAt)
                })
                .FirstOrDefault();
            if (row is null) return HeartbeatAgeSnapshot.Empty;
            return new HeartbeatAgeSnapshot(row.WithinMinute, row.WithinFiveMinutes, row.WithinFifteenMinutes, row.WithinHour, row.Total,
                Math.Max(0, (now - row.Oldest!.Value).TotalSeconds));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            log.LogWarning("Heartbeat age metrics unavailable: {ExceptionType}.", exception.GetType().Name);
            return HeartbeatAgeSnapshot.Empty;
        }
    }
}
