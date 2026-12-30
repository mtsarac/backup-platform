using BackupPlatform.Application.Backups;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Infrastructure.Scheduling;

internal sealed class BackupSchedulerRuntime(IServiceScopeFactory scopes, BackupSchedulingOptions options, TimeProvider time, ILogger<BackupSchedulerRuntime> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        using var timer = new PeriodicTimer(options.ReconcileInterval, time);
        try
        {
            do { await SweepOnceAsync(stoppingToken); }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public override Task StopAsync(CancellationToken cancellationToken) => base.StopAsync(CancellationToken.None);

    private async Task SweepOnceAsync(CancellationToken cancellationToken)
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
