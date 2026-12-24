using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Api.Storage;

public sealed class WorkspaceMoveWorker(
    IServiceScopeFactory scopes,
    WorkspaceMoveOptions options,
    ILogger<WorkspaceMoveWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.WorkerEnabled) return;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            await RestoreAsync(stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.PollSeconds));
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await ProcessDueAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    logger.LogWarning("Workspace move polling failed ({ExceptionType}); retrying on the next tick.", exception.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task RestoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var engine = scope.ServiceProvider.GetRequiredService<WorkspaceMoveEngine>();
            var restored = await engine.RestoreAsync(cancellationToken);
            if (restored > 0) logger.LogInformation("Restored {MoveCount} workspace moves before serving work.", restored);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning("Workspace move restore failed ({ExceptionType}); moves resume on the next tick.", exception.GetType().Name);
        }
    }

    private async Task ProcessDueAsync(CancellationToken cancellationToken)
    {
        List<Guid> due;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var databaseOptions = scope.ServiceProvider.GetRequiredService<DbContextOptions<PlatformDbContext>>();
            await using var context = PlatformOperationsDbContext.Create(databaseOptions);
            due = await context.WorkspaceMoves.AsNoTracking()
                .Where(move => move.State != WorkspaceMoveState.Completed && move.State != WorkspaceMoveState.Failed)
                .OrderBy(move => move.CreatedAt)
                .Select(move => move.Id)
                .Take(20)
                .ToListAsync(cancellationToken);
        }
        foreach (var moveId in due)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var engine = scope.ServiceProvider.GetRequiredService<WorkspaceMoveEngine>();
                while (await engine.ProcessAsync(moveId, cancellationToken))
                {
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning("Workspace move {MoveId} processing failed ({ExceptionType}).", moveId, exception.GetType().Name);
            }
        }
    }
}
