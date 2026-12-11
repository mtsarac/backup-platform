using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using BackupPlatform.Infrastructure.Persistence;

namespace BackupPlatform.Infrastructure.Backups;

public sealed class BackupTransferLease
{
    public long LockId { get; private set; }
    public Guid OwnerId { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
}

internal sealed class BackupTransferLeaseConfiguration : IEntityTypeConfiguration<BackupTransferLease>
{
    public void Configure(EntityTypeBuilder<BackupTransferLease> builder)
    {
        builder.ToTable("backup_transfer_leases");
        builder.HasKey(lease => lease.LockId);
        builder.Property(lease => lease.LockId).ValueGeneratedNever();
        builder.HasIndex(lease => lease.ExpiresAt);
    }
}

public sealed record BackupTransferLeaseOptions(TimeSpan Ttl, TimeSpan RenewEvery, TimeSpan SelfFenceMargin)
{
    public static BackupTransferLeaseOptions Default { get; } = new(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
}

public sealed class BackupTransferLeaseService(DbContextOptions<PlatformDbContext> dbOptions, BackupTransferLeaseOptions? timing = null)
{
    private static readonly TimeSpan FirstPoll = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan MaximumPoll = TimeSpan.FromSeconds(1);
    private readonly BackupTransferLeaseOptions _timing = timing ?? BackupTransferLeaseOptions.Default;

    public async Task<TransferLeaseHold> AcquireAsync(Guid connectionId, string key, CancellationToken cancellationToken)
    {
        var lockId = BackupTransferLock.Id(connectionId, key);
        var owner = Guid.NewGuid();
        var poll = FirstPoll;
        while (true)
        {
            if (await TryAcquireAsync(lockId, owner, cancellationToken).ConfigureAwait(false)) return new TransferLeaseHold(this, lockId, owner, _timing);
            await Task.Delay(poll, cancellationToken).ConfigureAwait(false);
            poll = TimeSpan.FromMilliseconds(Math.Min(poll.TotalMilliseconds * 2, MaximumPoll.TotalMilliseconds));
        }
    }

    private async Task<bool> TryAcquireAsync(long lockId, Guid owner, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(dbOptions);
        return await BackupTransferLeases.TryTakeAsync(context, lockId, owner, _timing.Ttl, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<bool> RenewAsync(long lockId, Guid owner, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(dbOptions);
        var seconds = _timing.Ttl.TotalSeconds;
        return await context.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE backup_transfer_leases SET \"ExpiresAt\" = clock_timestamp() + make_interval(secs => {seconds}) WHERE \"LockId\" = {lockId} AND \"OwnerId\" = {owner}",
            cancellationToken).ConfigureAwait(false) == 1;
    }

    internal async Task ReleaseAsync(long lockId, Guid owner)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await using var context = PlatformOperationsDbContext.Create(dbOptions);
            await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM backup_transfer_leases WHERE \"LockId\" = {lockId} AND \"OwnerId\" = {owner}", timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }
    }
}

public sealed class TransferLeaseHold : IAsyncDisposable
{
    private readonly BackupTransferLeaseService _service;
    private readonly long _lockId;
    private readonly Guid _owner;
    private readonly CancellationTokenSource _lost = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _renewal;
    private int _disposed;

    internal TransferLeaseHold(BackupTransferLeaseService service, long lockId, Guid owner, BackupTransferLeaseOptions timing)
    {
        _service = service;
        _lockId = lockId;
        _owner = owner;
        _lost.CancelAfter(timing.Ttl - timing.SelfFenceMargin);
        _renewal = RenewAsync(timing, _stop.Token);
    }

    public CancellationToken Lost => _lost.Token;

    private async Task RenewAsync(BackupTransferLeaseOptions timing, CancellationToken cancellationToken)
    {
        var wait = timing.RenewEvery;
        try
        {
            while (true)
            {
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
                var asked = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    attempt.CancelAfter(timing.RenewEvery);
                    if (!await _service.RenewAsync(_lockId, _owner, attempt.Token).ConfigureAwait(false))
                    {
                        await _lost.CancelAsync().ConfigureAwait(false);
                        return;
                    }
                    _lost.CancelAfter(Max(timing.Ttl - timing.SelfFenceMargin - asked.Elapsed, TimeSpan.Zero));
                    wait = timing.RenewEvery;
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    wait = TimeSpan.FromSeconds(1);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _stop.CancelAsync().ConfigureAwait(false);
        await _renewal.ConfigureAwait(false);
        _stop.Dispose();
        await _service.ReleaseAsync(_lockId, _owner).ConfigureAwait(false);
        _lost.Dispose();
    }
}

internal static class BackupTransferLeases
{
    public static async Task<bool> TryTakeAsync(PlatformDbContext context, long lockId, Guid owner, TimeSpan ttl, CancellationToken cancellationToken)
    {
        var seconds = ttl.TotalSeconds;
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM backup_transfer_leases WHERE "LockId" IN (
                SELECT "LockId" FROM backup_transfer_leases WHERE "ExpiresAt" < clock_timestamp() - interval '1 hour' FOR UPDATE SKIP LOCKED)
            """, cancellationToken).ConfigureAwait(false);
        return await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO backup_transfer_leases ("LockId", "OwnerId", "ExpiresAt")
            VALUES ({lockId}, {owner}, clock_timestamp() + make_interval(secs => {seconds}))
            ON CONFLICT ("LockId") DO UPDATE SET "OwnerId" = EXCLUDED."OwnerId", "ExpiresAt" = EXCLUDED."ExpiresAt"
            WHERE backup_transfer_leases."ExpiresAt" <= clock_timestamp()
            """, cancellationToken).ConfigureAwait(false) == 1;
    }
}
