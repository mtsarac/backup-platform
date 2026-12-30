using BackupPlatform.Identity;

namespace BackupPlatform.Api.Accounts;

public sealed class AccountDeletionWorker(IServiceScopeFactory scopes, TimeProvider time, ILogger<AccountDeletionWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(TimeSpan.FromHours(1), time, logger, "Account deletion sweep failed; it will run again on its next tick.", async token =>
        {
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IIdentityStore>();
            var now = time.GetUtcNow();
            foreach (var userId in await store.ListDueAccountDeletionsAsync(now.AddDays(-AccountDeletionPolicy.GraceDays), token))
                await store.DeleteDueAccountAsync(userId, now, token);
        }, stoppingToken);
}
