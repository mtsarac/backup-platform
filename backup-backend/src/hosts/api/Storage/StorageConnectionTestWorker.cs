using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Storage;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Api.Storage;

public sealed class StorageConnectionTestWorker(
    IServiceScopeFactory scopes,
    DbContextOptions<PlatformDbContext> options,
    StorageConnectionTestOptions settings,
    IBackupStorageResolver storages,
    TimeProvider time,
    ILogger<StorageConnectionTestWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(settings.SweepInterval, time);
        try
        {
            do
            {
                try
                {
                    await RunSweepAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    logger.LogError(exception, "Storage connection test sweep failed.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public async Task<int> RunSweepAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        List<DueConnection> candidates;
        await using (var db = PlatformOperationsDbContext.Create(options))
        {
            candidates = await db.StorageConnections.AsNoTracking()
                .Where(connection => connection.ProviderType == StorageProviderTypes.Central
                    && connection.Ownership == StorageOwnership.PlatformManaged
                    && connection.Enabled && !connection.AdministrativelyDisabled)
                .Select(connection => new DueConnection(connection.TenantId, connection.Id, connection.LastTestStatus, connection.LastTestedAt))
                .ToListAsync(cancellationToken);
        }

        var tested = 0;
        foreach (var candidate in candidates)
        {
            if (!StorageConnectionTestSchedule.IsDue(candidate.LastTestStatus, candidate.LastTestedAt, now, settings)) continue;
            if (storages.Resolve(candidate.TenantId, StorageProviderTypes.Central, StorageProviderTypes.Central) is null) continue;
            await using var scope = scopes.CreateAsyncScope();
            var service = scope.ServiceProvider.GetRequiredService<StorageConnectionService>();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(settings.Timeout);
            try
            {
                var result = await service.TestAsync(StorageScope.Automated, candidate.ConnectionId, UserId.System, timeout.Token);
                if (result.Value?.Test.Status == StorageTestStatus.Failed)
                    logger.LogWarning("Storage connection test for {ConnectionId} recorded a failure ({Code}); it retries after {RetryDelay}.",
                        candidate.ConnectionId, result.Value.Test.Code, settings.RetryDelay);
                if (result.Succeeded) tested++;
                else logger.LogWarning("Storage connection test for {ConnectionId} did not record a result ({Outcome}, {Code}).",
                    candidate.ConnectionId, result.Outcome, result.Code);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                logger.LogWarning("Storage connection test for {ConnectionId} timed out after {Timeout}.", candidate.ConnectionId, settings.Timeout);
                await RecordTimeoutAsync(service, candidate.ConnectionId, cancellationToken);
            }
            catch (Exception exception)
            {
                logger.LogWarning("Storage connection test for {ConnectionId} failed unexpectedly ({ExceptionType}).",
                    candidate.ConnectionId, exception.GetType().Name);
            }
        }
        return tested;
    }

    private async Task RecordTimeoutAsync(StorageConnectionService service, Guid connectionId, CancellationToken cancellationToken)
    {
        try
        {
            await service.RecordFailedTestAsync(StorageScope.Automated, connectionId,
                new StorageTestResult(StorageTestStatus.Failed, StorageTestCodes.Timeout, StorageTestMessages.For(StorageTestCodes.Timeout)),
                UserId.System, cancellationToken);
        }
        catch (Exception exception)
        {
            logger.LogWarning("Recording the timeout for storage connection {ConnectionId} failed ({ExceptionType}).", connectionId, exception.GetType().Name);
        }
    }

    private sealed record DueConnection(TenantId TenantId, Guid ConnectionId, StorageTestStatus? LastTestStatus, DateTimeOffset? LastTestedAt);
}
