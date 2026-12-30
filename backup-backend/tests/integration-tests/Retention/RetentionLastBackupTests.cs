using BackupPlatform.Domain.Backups;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BackupPlatform.IntegrationTests;

public sealed class RetentionLastBackupTests
{
    [Fact]
    public async Task NewestAvailableBackupSurvivesAndAnOlderBackupExpires()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            var world = new RetentionWorld(harness.Database);
            var agent = await harness.AddAgentAsync();
            var job = await RetentionKit.AddJobAsync(harness, agent, RetentionKit.Policy(keepFor: TimeSpan.FromDays(1)));
            var first = await RetentionKit.SeedAsync(harness, agent, job, RetentionWorld.Accepted);
            var second = await RetentionKit.SeedAsync(harness, agent, job, RetentionWorld.Accepted.AddHours(1));
            var now = RetentionWorld.Accepted.AddDays(2);
            var store = world.Store();
            await store.ApplyExpiredRetentionAsync(now, 100, default);
            Assert.Equal(BackupReplicaStatus.DeletePending, (await world.ReplicaAsync(first.ReplicaId)).Status);
            Assert.Equal(BackupReplicaStatus.Available, (await world.ReplicaAsync(second.ReplicaId)).Status);
            var third = await RetentionKit.SeedAsync(harness, agent, job, now.AddHours(1));
            await store.ApplyExpiredRetentionAsync(now.AddDays(1), 100, default);
            Assert.Equal(BackupReplicaStatus.DeletePending, (await world.ReplicaAsync(second.ReplicaId)).Status);
            Assert.Equal(BackupReplicaStatus.Available, (await world.ReplicaAsync(third.ReplicaId)).Status);
        });
    }

    [Fact]
    public async Task ProtectedJobsDoNotBlockOtherTenantsAndManualDeletionRemainsAvailable()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            var world = new RetentionWorld(harness.Database);
            var policy = RetentionKit.Policy(keepFor: TimeSpan.FromDays(1));
            var protectedBackup = await world.SeedAsync(policy, RetentionWorld.Accepted);
            var agent = await harness.AddAgentAsync();
            var job = await RetentionKit.AddJobAsync(harness, agent, policy);
            var first = await RetentionKit.SeedAsync(harness, agent, job, RetentionWorld.Accepted.AddHours(1));
            var second = await RetentionKit.SeedAsync(harness, agent, job, RetentionWorld.Accepted.AddHours(2));
            var now = RetentionWorld.Accepted.AddDays(2);
            var store = world.Store();
            await store.ApplyExpiredRetentionAsync(now, 100, default);
            Assert.Equal(BackupReplicaStatus.DeletePending, (await world.ReplicaAsync(first.ReplicaId)).Status);
            Assert.Equal(BackupReplicaStatus.Available, (await world.ReplicaAsync(protectedBackup.ReplicaId)).Status);
            Assert.Equal(BackupReplicaStatus.Available, (await world.ReplicaAsync(second.ReplicaId)).Status);
            await world.RequestDeleteAsync(store, protectedBackup, now);
            Assert.Equal(BackupDeleteReason.Manual, (await world.ReplicaAsync(protectedBackup.ReplicaId)).DeleteReason);
        });
    }

    [Fact]
    public async Task ConcurrentScansKeepTheNewestBackup()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            var world = new RetentionWorld(harness.Database);
            var agent = await harness.AddAgentAsync();
            var job = await RetentionKit.AddJobAsync(harness, agent, RetentionKit.Policy(keepFor: TimeSpan.FromDays(1)));
            var first = await RetentionKit.SeedAsync(harness, agent, job, RetentionWorld.Accepted);
            var second = await RetentionKit.SeedAsync(harness, agent, job, RetentionWorld.Accepted.AddHours(1));
            var now = RetentionWorld.Accepted.AddDays(2);
            var gate = new RaceGate();
            var tasks = Enumerable.Range(0, 2).Select(_ => gate.Run(() => world.Store().ApplyExpiredRetentionAsync(now, 100, default))).ToArray();
            gate.Open();
            await Task.WhenAll(tasks);
            Assert.Equal(BackupReplicaStatus.DeletePending, (await world.ReplicaAsync(first.ReplicaId)).Status);
            Assert.Equal(BackupReplicaStatus.Available, (await world.ReplicaAsync(second.ReplicaId)).Status);
        });
    }

    [Fact]
    public async Task AManualDeleteThatStartsFirstCannotCauseRetentionToDeleteTheOtherBackup()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            var world = new RetentionWorld(harness.Database);
            var agent = await harness.AddAgentAsync();
            var job = await RetentionKit.AddJobAsync(harness, agent, RetentionKit.Policy(keepFor: TimeSpan.FromDays(1)));
            var older = await RetentionKit.SeedAsync(harness, agent, job, RetentionWorld.Accepted);
            var newer = await RetentionKit.SeedAsync(harness, agent, job, RetentionWorld.Accepted.AddHours(1));
            var now = RetentionWorld.Accepted.AddDays(2);
            await using var connection = await RuntimeSession.OpenPlatformAsync(harness.Database.ConnectionString);
            await using var transaction = await connection.BeginTransactionAsync();
            await using (var hold = new NpgsqlCommand("SELECT 1 FROM backup_artifacts WHERE \"Id\" = @id FOR UPDATE", connection, transaction))
            {
                hold.Parameters.AddWithValue("id", newer.ArtifactId);
                await hold.ExecuteScalarAsync();
            }
            var manual = world.Store().RequestDeleteAsync(newer.TenantId, newer.ArtifactId, Guid.NewGuid(), now, default);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await using var probe = new NpgsqlConnection(harness.Database.ConnectionString);
            await probe.OpenAsync(deadline.Token);
            while (true)
            {
                await using var probeTransaction = await probe.BeginTransactionAsync(deadline.Token);
                await using var command = new NpgsqlCommand("SELECT pg_try_advisory_xact_lock(hashtextextended(@tenant, 4778394325016135426))", probe, probeTransaction);
                command.Parameters.AddWithValue("tenant", newer.TenantId.Value.ToString());
                var acquired = (bool)(await command.ExecuteScalarAsync(deadline.Token))!;
                await probeTransaction.RollbackAsync(deadline.Token);
                if (!acquired) break;
                await Task.Delay(10, deadline.Token);
            }
            var scan = world.Store().ApplyExpiredRetentionAsync(now, 100, deadline.Token);
            await transaction.CommitAsync(deadline.Token);
            await manual.WaitAsync(deadline.Token);
            await scan;
            Assert.Equal(BackupReplicaStatus.Available, (await world.ReplicaAsync(older.ReplicaId)).Status);
            Assert.Equal(BackupDeleteReason.Manual, (await world.ReplicaAsync(newer.ReplicaId)).DeleteReason);
        });
    }

    [Fact]
    public async Task HistoricalRetentionPendingIsNotRescued()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            var world = new RetentionWorld(harness.Database);
            var backup = await world.SeedAsync(RetentionKit.Policy(keepFor: TimeSpan.FromDays(1), grace: TimeSpan.FromHours(1)), withNewer: true);
            var now = RetentionWorld.Accepted.AddDays(2);
            await using (var context = harness.Database.CreatePlatformContext())
            {
                var artifact = await context.BackupArtifacts.Include(row => row.Replicas).SingleAsync(row => row.Id == backup.ArtifactId);
                Assert.Equal(1, artifact.ApplyRetention(now, artifact.Replicas.Select(replica => replica.Id).ToHashSet()));
                await context.SaveChangesAsync();
            }
            var store = world.Store();
            await store.ApplyExpiredRetentionAsync(now, 100, default);
            var pending = await world.ReplicaAsync(backup.ReplicaId);
            Assert.Equal(BackupReplicaStatus.DeletePending, pending.Status);
            Assert.Equal(BackupDeleteReason.RetentionExpired, pending.DeleteReason);
            Assert.NotNull(await RetentionWorld.ClaimAsync(store, backup, now.AddHours(1)));
        });
    }
    [Fact]
    public async Task DeletePendingCopyPastGraceStillProtectsTheLastCompleteBackupAtTheDeletionClaim()
    {
        await BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
        {
            var world = new RetentionWorld(harness.Database);
            var agent = await harness.AddAgentAsync();
            var job = await RetentionKit.AddJobAsync(harness, agent,
                RetentionKit.Policy(keepFor: TimeSpan.FromHours(1), grace: TimeSpan.FromHours(1)));
            var t0 = RetentionWorld.Accepted;
            var lastComplete = await RetentionKit.SeedAsync(harness, agent, job, t0);
            var newerComplete = await RetentionKit.SeedAsync(harness, agent, job, t0.AddMinutes(30));
            var store = world.Store();
            await store.ApplyExpiredRetentionAsync(t0.AddHours(2), 100, default);
            var marked = await world.ReplicaAsync(lastComplete.ReplicaId);
            Assert.Equal(BackupReplicaStatus.DeletePending, marked.Status);
            Assert.Equal(BackupDeleteReason.RetentionExpired, marked.DeleteReason);

            await using (var context = harness.Database.CreatePlatformContext())
            {
                var at = t0.AddHours(2);
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE backup_replicas SET "Status" = 'Deleted', "DeleteRequestedAt" = {at}, "DeleteReason" = 'Manual',
                        "DeleteAfter" = {at.AddHours(1)}, "DeletedAt" = {at}, "DeleteAttempts" = 1
                    WHERE "Id" = {newerComplete.ReplicaId}
                    """);
            }
            _ = await RetentionKit.SeedAsync(harness, agent, job, t0.AddHours(2).AddMinutes(30),
                skippedFiles: new BackupSkippedFiles(1, [new BackupSkippedFileEntry("skipped.txt", "Locked")]));

            var claims = await store.ClaimDueDeletionsAsync("node-a", marked.DeleteAfter!.Value, RetentionWorld.Lease, 500, default);
            Assert.DoesNotContain(claims, claim => claim.ReplicaId == lastComplete.ReplicaId);
        });
    }
}
