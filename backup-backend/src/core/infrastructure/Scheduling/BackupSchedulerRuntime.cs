using BackupPlatform.Application.Backups;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Quartz;

namespace BackupPlatform.Infrastructure.Scheduling;

internal sealed class BackupSchedulerRuntime(ISchedulerFactory factory, IServiceScopeFactory scopes, BackupSchedulingOptions options, TimeProvider time, ILogger<BackupSchedulerRuntime> logger) : BackgroundService
{
    private IScheduler? _scheduler;
    private readonly object _stopLock = new();
    private Task? _stopTask;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        using var timer = new PeriodicTimer(options.ReconcileInterval, time);
        try
        {
            do
            {
                await StartSchedulerAsync(stoppingToken);
                await SweepOnceAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            logger.LogDebug(new EventId(7101, "ReconciliationStopped"), "Backup scheduler reconciliation stopped; cancellation requested: {Cancelled}.", stoppingToken.IsCancellationRequested);
        }
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_stopLock) return _stopTask ??= StopCoreAsync();
    }

    private async Task StopCoreAsync()
    {
        logger.LogDebug(new EventId(7100, "RuntimeStopping"), "Backup scheduler runtime stopping.");
        await base.StopAsync(CancellationToken.None);
        if (_scheduler is { Status: not SchedulerStatus.Shutdown })
        {
            logger.LogDebug(new EventId(7102, "QuartzShutdownRequested"), "Backup scheduler Quartz shutdown requested.");
            await _scheduler.Shutdown(waitForJobsToComplete: true, CancellationToken.None);
            logger.LogDebug(new EventId(7103, "QuartzShutdownCompleted"), "Backup scheduler Quartz shutdown completed.");
        }
        logger.LogDebug(new EventId(7104, "RuntimeStopped"), "Backup scheduler runtime stopped.");
    }

    private async Task StartSchedulerAsync(CancellationToken cancellationToken)
    {
        if (_scheduler is { Status: SchedulerStatus.Running }) return;
        try
        {
            _scheduler = await factory.GetScheduler(cancellationToken);
            await _scheduler.Start(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _scheduler = null;
            logger.LogError(exception, "The backup wake-up scheduler could not start; sweeps keep running and will retry.");
        }
    }

    internal async Task SweepOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var report = await scope.ServiceProvider.GetRequiredService<BackupScheduleService>().SweepAsync(cancellationToken);
            foreach (var error in report.Errors) logger.LogError(error, "A scheduling sweep step failed.");
            if (report.JobsEvaluated + report.RunsExpired != 0)
                logger.LogInformation("Scheduling sweep: {Evaluated} jobs evaluated, {Created} runs created, {Expired} unclaimed runs expired.", report.JobsEvaluated, report.RunsCreated, report.RunsExpired);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "The scheduling sweep failed.");
        }
    }
}
