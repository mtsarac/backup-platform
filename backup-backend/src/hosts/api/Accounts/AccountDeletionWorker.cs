using BackupPlatform.Identity;

namespace BackupPlatform.Api.Accounts;

public sealed class AccountDeletionWorker(IServiceScopeFactory scopes, TimeProvider time, ILogger<AccountDeletionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), time);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var store = scope.ServiceProvider.GetRequiredService<IIdentityStore>();
                var now = time.GetUtcNow();
                foreach (var userId in await store.ListDueAccountDeletionsAsync(now.AddDays(-AccountDeletionPolicy.GraceDays), stoppingToken))
                {
                    await store.DeleteDueAccountAsync(userId, now, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception) { logger.LogError("Account deletion sweep failed with {ExceptionType}", exception.GetType().Name); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
