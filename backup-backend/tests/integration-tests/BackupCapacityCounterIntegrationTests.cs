using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Infrastructure.ManagedService;
using Npgsql;
using static BackupPlatform.IntegrationTests.BackupStoreHarness;

namespace BackupPlatform.IntegrationTests;

public sealed class BackupCapacityCounterIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private readonly BackupStoreHarness _kit = new(fixture);

    [Fact]
    public async Task ClaimRenewalAndCompletionAccountEveryScope()
    {
        var agent = await _kit.AddAgentAsync();
        var job = await _kit.AddJobAsync(agent);
        var store = _kit.Store(Limits(agent: 1));
        await _kit.StartRunAsync(store, job, "accounting", T0);

        var claim = (await ClaimAsync(store, agent, T0))!;
        Assert.Equal(new Held(1, 1, 1), await HeldAsync(fixture, agent.TenantId.Value, agent.AgentId.Value));
        Assert.True(await MarkerAsync(fixture, claim.Attempt.Id));

        Assert.NotNull(await store.RenewLeaseAsync(Command(claim, T0.AddSeconds(1)), Lease, default));
        Assert.Equal(new Held(1, 1, 1), await HeldAsync(fixture, agent.TenantId.Value, agent.AgentId.Value));

        await StartAttemptAsync(store, claim, T0.AddSeconds(2));
        Assert.Equal(new Held(1, 1, 1), await HeldAsync(fixture, agent.TenantId.Value, agent.AgentId.Value));

        await CompleteAsync(store, claim, Failed("PreCheckFailed"), T0.AddSeconds(3));
        Assert.Equal(new Held(0, 0, 0), await HeldAsync(fixture, agent.TenantId.Value, agent.AgentId.Value));
        Assert.False(await MarkerAsync(fixture, claim.Attempt.Id));

        Assert.Equal(BackupMutationResult.Accepted, await store.CompleteAttemptAsync(Command(claim, T0.AddSeconds(3)), Failed("PreCheckFailed"), default));
        Assert.Equal(new Held(0, 0, 0), await HeldAsync(fixture, agent.TenantId.Value, agent.AgentId.Value));
    }

    [Theory]
    [InlineData("Succeeded")]
    [InlineData("Failed")]
    [InlineData("Cancelled")]
    [InlineData("AgentLost")]
    public async Task EveryTerminalEndingReleasesTheHoldExactlyOnce(string ending)
    {
        var agent = await _kit.AddAgentAsync();
        var job = await _kit.AddJobAsync(agent);
        var store = _kit.Store(Limits(agent: 1));
        var run = await _kit.StartRunAsync(store, job, "ending", T0);
        var claim = (await ClaimAsync(store, agent, T0))!;
        await StartAttemptAsync(store, claim, T0);
        var at = T0.AddSeconds(30);

        switch (ending)
        {
            case "Succeeded":
                await CompleteAsync(store, claim, Success(at), at);
                break;
            case "Failed":
                await CompleteAsync(store, claim, Failed("PreCheckFailed"), at);
                break;
            case "Cancelled":
                await store.RequestCancellationAsync(agent.TenantId, run.Id, T0.AddSeconds(10), default);
                await CompleteAsync(store, claim, Cancelled(), at);
                break;
            default:
                await store.ExpireStaleAsync(T0 + Lease, default);
                break;
        }

        Assert.Equal(new Held(0, 0, 0), await HeldAsync(fixture, agent.TenantId.Value, agent.AgentId.Value));
        Assert.False(await MarkerAsync(fixture, claim.Attempt.Id));
        await _kit.StartRunAsync(store, job, "next", at);
        var next = (await ClaimAsync(store, agent, at))!;
        await CompleteAsync(store, next, Failed("PreCheckFailed"), at);
    }

    [Fact]
    public async Task ExpiredLeaseStaysHeldUntilItExpiresThenReleasesBeforeCleanup()
    {
        var agent = await _kit.AddAgentAsync();
        var job = await _kit.AddJobAsync(agent);
        var store = _kit.Store(Limits(agent: 1));
        var run = await _kit.StartRunAsync(store, job, "expiry", T0);
        var claim = (await ClaimAsync(store, agent, T0))!;
        await StartAttemptAsync(store, claim, T0);

        await store.ReconcileCapacityAsync(T0 + Lease - TimeSpan.FromSeconds(1), default);
        Assert.True(await MarkerAsync(fixture, claim.Attempt.Id));
        Assert.Equal(1, (await HeldAsync(fixture, agent.TenantId.Value, agent.AgentId.Value)).Agent);

        await store.ReconcileCapacityAsync(T0 + Lease, default);
        Assert.False(await MarkerAsync(fixture, claim.Attempt.Id));
        Assert.Equal(0, (await HeldAsync(fixture, agent.TenantId.Value, agent.AgentId.Value)).Agent);
        Assert.Equal(BackupStatus.Running, (await store.GetRunAsync(agent.TenantId, run.Id, default))!.CurrentAttempt.Status);

        Assert.Equal(1, await store.ExpireStaleAsync(T0 + Lease, default));
        Assert.Equal(BackupStatus.AgentLost, (await store.GetRunAsync(agent.TenantId, run.Id, default))!.CurrentAttempt.Status);
        Assert.Equal(new Held(0, 0, 0), await HeldAsync(fixture, agent.TenantId.Value, agent.AgentId.Value));
    }

    [Fact]
    public Task AbandonedUploadRecoveryReleasesEveryHoldBeforeReconciliation() => WithIsolatedDatabaseAsync(async kit =>
    {
        var a = await kit.AddAgentAsync();
        var b = await kit.AddAgentAsync();
        var job = await kit.AddJobAsync(a);
        var otherJob = await kit.AddJobAsync(b);
        var store = kit.Store(Limits(agent: 1, tenant: 1, global: 1));
        var run = await kit.StartRunAsync(store, job, "upload-recovery", T0);
        var claim = (await ClaimAsync(store, a, T0))!;
        await StartAttemptAsync(store, claim, T0);
        Assert.Equal(new Held(1, 1, 1), await HeldAsync(kit.Database, a.TenantId.Value, a.AgentId.Value));
        await kit.Database.ExecuteAsync($"""
            INSERT INTO quota_reservations ("RunId", "TenantId", "Bytes", "CreatedAt", "ExpiresAt")
            VALUES ('{run.Id}', '{a.TenantId.Value}', 1024, now(), now() + interval '1 hour') ON CONFLICT DO NOTHING;
            INSERT INTO central_upload_sessions ("Id", "TenantId", "AttemptId", "ReservationId", "State", "TemporaryKey", "FinalKey", "BytesWritten", "LeaseUntil", "CreatedAt", "UpdatedAt")
            VALUES (gen_random_uuid(), '{a.TenantId.Value}', '{claim.Attempt.Id}', '{run.Id}', 'Open', 'tmp/recovery', 'final/recovery', 0, now() - interval '1 hour', now() - interval '2 hours', now() - interval '2 hours');
            """);

        var sessions = new CentralUploadSessionStore(kit.Database.Options);
        await sessions.ReleaseAfterRecoveryAsync(a.TenantId.Value, run.Id, claim.Attempt.Id, abandonRun: true, T0.AddHours(1), default);

        Assert.Equal(new Held(0, 0, 0), await HeldAsync(kit.Database, a.TenantId.Value, a.AgentId.Value));
        await kit.StartRunAsync(store, otherJob, "after-recovery", T0.AddHours(1));
        Assert.NotNull(await ClaimAsync(store, b, T0.AddHours(1)));
    });

    [Fact]
    public Task ATenantSessionCannotChangeAReservation() => WithIsolatedDatabaseAsync(async kit =>
    {
        var agent = await kit.AddAgentAsync();
        var job = await kit.AddJobAsync(agent);
        var store = kit.Store(Limits(agent: 1));
        await kit.StartRunAsync(store, job, "tenant-reservation", T0);
        var claim = (await ClaimAsync(store, agent, T0))!;
        await StartAttemptAsync(store, claim, T0);

        var builder = new NpgsqlConnectionStringBuilder(kit.Database.ConnectionString) { Pooling = false };
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await using (var scope = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{agent.TenantId.Value}', false)", connection))
            await scope.ExecuteNonQueryAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var delete = new NpgsqlCommand($"DELETE FROM backup_capacity_reservations WHERE \"AttemptId\" = '{claim.Attempt.Id}'", connection, transaction);
        var failure = await Assert.ThrowsAsync<PostgresException>(() => delete.ExecuteNonQueryAsync());
        Assert.Contains("platform operation", failure.MessageText, StringComparison.Ordinal);
        await transaction.RollbackAsync();

        Assert.Equal(new Held(1, 1, 1), await HeldAsync(kit.Database, agent.TenantId.Value, agent.AgentId.Value));
    });

    [Fact]
    public async Task RetryStartsANewHoldWithoutDoubleCounting()
    {
        var agent = await _kit.AddAgentAsync();
        var job = await _kit.AddJobAsync(agent);
        var store = _kit.Store(Limits(agent: 1));
        await _kit.StartRunAsync(store, job, "retry", T0);
        var first = (await ClaimAsync(store, agent, T0))!;
        await StartAttemptAsync(store, first, T0);
        await CompleteAsync(store, first, Failed("OperationTimedOut"), T0.AddSeconds(5));
        Assert.Equal(new Held(0, 0, 0), await HeldAsync(fixture, agent.TenantId.Value, agent.AgentId.Value));

        Assert.Contains(await store.StartDueRetriesAsync(T0.AddMinutes(10), 500, default), started => started.RunId == first.Run.Id);
        var second = (await ClaimAsync(store, agent, T0.AddMinutes(10)))!;
        Assert.Equal(2, second.Attempt.Number);
        Assert.Equal(new Held(1, 1, 1), await HeldAsync(fixture, agent.TenantId.Value, agent.AgentId.Value));

        await CompleteAsync(store, second, Failed("PreCheckFailed"), T0.AddMinutes(10));
        Assert.Equal(new Held(0, 0, 0), await HeldAsync(fixture, agent.TenantId.Value, agent.AgentId.Value));
    }

    [Fact]
    public async Task ReconcilerRepairsACorruptedCounterAndMarker()
    {
        var agent = await _kit.AddAgentAsync();
        var job = await _kit.AddJobAsync(agent);
        var store = _kit.Store(Limits(agent: 1));
        await _kit.StartRunAsync(store, job, "repair", T0);
        var claim = (await ClaimAsync(store, agent, T0))!;

        await ExecuteRuntimeAsync($"UPDATE backup_capacity_counters SET \"Held\" = 42 WHERE \"Scope\" = 'agent' AND \"TenantId\" = '{agent.TenantId.Value}' AND \"AgentId\" = '{agent.AgentId.Value}'");
        await store.ReconcileCapacityAsync(T0, default);
        Assert.Equal(new Held(1, 1, 1), await HeldAsync(fixture, agent.TenantId.Value, agent.AgentId.Value));

        await ExecuteRuntimeAsync($"DELETE FROM backup_capacity_reservations WHERE \"AttemptId\" = '{claim.Attempt.Id}'");
        Assert.Equal(new Held(0, 0, 0), await HeldAsync(fixture, agent.TenantId.Value, agent.AgentId.Value));

        await store.ReconcileCapacityAsync(T0, default);
        Assert.True(await MarkerAsync(fixture, claim.Attempt.Id));
        Assert.Equal(new Held(1, 1, 1), await HeldAsync(fixture, agent.TenantId.Value, agent.AgentId.Value));
        await CompleteAsync(store, claim, Failed("PreCheckFailed"), T0);
    }

    [Fact]
    public async Task DirectSqlLeaseTransitionsAccountAndRollBackTogether()
    {
        var agent = await _kit.AddAgentAsync();
        var job = await _kit.AddJobAsync(agent);
        var run = await _kit.StartRunAsync(_kit.Store(), job, "direct", T0);
        var attemptId = run.CurrentAttempt.Id;
        var token = Guid.NewGuid();
        var expires = T0 + Lease;

        await using var connection = await RuntimeSession.OpenPlatformAsync(fixture.ConnectionString);
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await ExecuteAsync(connection, $"UPDATE backup_run_attempts SET \"Status\" = 2, \"LeaseToken\" = '{token}', \"LeaseExpiresAt\" = '{expires:O}' WHERE \"Id\" = '{attemptId}'", transaction);
            Assert.Equal(1, (await HeldAsync(connection, transaction, agent.TenantId.Value, agent.AgentId.Value)).Agent);
            await transaction.RollbackAsync();
        }
        Assert.Equal(0, (await HeldAsync(connection, null, agent.TenantId.Value, agent.AgentId.Value)).Agent);
        Assert.False(await MarkerAsync(connection, attemptId));

        await ExecuteAsync(connection, $"UPDATE backup_run_attempts SET \"Status\" = 2, \"LeaseToken\" = '{token}', \"LeaseExpiresAt\" = '{expires:O}' WHERE \"Id\" = '{attemptId}'");
        Assert.Equal(1, (await HeldAsync(connection, null, agent.TenantId.Value, agent.AgentId.Value)).Agent);

        await ExecuteAsync(connection, $"UPDATE backup_run_attempts SET \"Status\" = 5, \"TerminalReason\" = 'PreCheckFailed', \"CompletedAt\" = '{T0.AddSeconds(20):O}' WHERE \"Id\" = '{attemptId}'");
        Assert.Equal(0, (await HeldAsync(connection, null, agent.TenantId.Value, agent.AgentId.Value)).Agent);
    }

    [Fact]
    public async Task ReconciliationWhileClaimsRunKeepsCountersEqualToTheAttempts()
    {
        await WithIsolatedDatabaseAsync(async kit =>
        {
            var limits = Limits(agent: 1, tenant: 2, global: 3);
            var agents = new List<StoreAgent>();
            for (var tenant = 0; tenant < 3; tenant++)
            {
                var tenantId = await kit.AddTenantAsync();
                for (var agent = 0; agent < 2; agent++)
                {
                    var slot = new StoreAgent(tenantId, await kit.AddAgentToAsync(tenantId));
                    agents.Add(slot);
                    await BacklogAsync(kit, slot, 4);
                }
            }

            var reconciling = Task.Run(async () =>
            {
                for (var round = 0; round < 20; round++) await kit.Store(limits).ReconcileCapacityAsync(T0, default);
            });
            var claims = (await Task.WhenAll(agents.SelectMany(agent => Enumerable.Range(0, 4)
                .Select(_ => Task.Run(() => ClaimAsync(kit.Store(limits), agent, T0)))))).OfType<BackupClaim>().ToList();
            await reconciling;

            await kit.Store(limits).ReconcileCapacityAsync(T0, default);
            Assert.Equal(3, claims.Count);
            await using var connection = await RuntimeSession.OpenPlatformAsync(kit.Database.ConnectionString);
            await using var command = new NpgsqlCommand("SELECT (SELECT \"Held\" FROM backup_capacity_counters WHERE \"Scope\" = 'global'), (SELECT count(*) FROM backup_run_attempts WHERE \"Status\" IN (2, 3))", connection);
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(reader.GetInt64(1), reader.GetInt32(0));
        });
    }

    [Fact]
    public Task AdmissionWaitsOnTheTenantCounterAndReservesAfterItIsReleased() => WithIsolatedDatabaseAsync(async kit =>
    {
        var agent = await kit.AddAgentAsync();
        var job = await kit.AddJobAsync(agent);
        var store = kit.Store(Limits(agent: 1));
        await kit.StartRunAsync(store, job, "counter-wait", T0);

        await using var connection = await RuntimeSession.OpenPlatformAsync(kit.Database.ConnectionString);
        await using var transaction = await connection.BeginTransactionAsync();
        await ExecuteAsync(connection, $"""
            INSERT INTO backup_capacity_counters ("Scope", "TenantId", "AgentId", "Held", "UpdatedAt")
            VALUES ('tenant', '{agent.TenantId.Value}', '{Guid.Empty}', 0, now()) ON CONFLICT DO NOTHING
            """, transaction);
        await ExecuteAsync(connection, $"""
            SELECT 1 FROM backup_capacity_counters
            WHERE "Scope" = 'tenant' AND "TenantId" = '{agent.TenantId.Value}' AND "AgentId" = '{Guid.Empty}' FOR UPDATE
            """, transaction);

        var claim = Task.Run(() => ClaimAsync(store, agent, T0));
        try
        {
            await WaitUntilBlockedByAsync(kit.Database.ConnectionString, "backup_capacity_counters");
            Assert.False(claim.IsCompleted);
        }
        finally
        {
            await transaction.RollbackAsync();
            await claim.WaitAsync(TimeSpan.FromSeconds(10));
        }
    });

    [Fact]
    public Task AFullyHeldScopeDeniesWithoutWaitingForTheCounterRowLock() => WithIsolatedDatabaseAsync(async kit =>
    {
        var agent = await kit.AddAgentAsync();
        var job = await kit.AddJobAsync(agent);
        var store = kit.Store(Limits(agent: 1, tenant: 1, global: 1));
        await kit.StartRunAsync(store, job, "full-counter", T0);

        await using var connection = await RuntimeSession.OpenPlatformAsync(kit.Database.ConnectionString);
        await ExecuteAsync(connection, """
            INSERT INTO backup_capacity_counters ("Scope", "TenantId", "AgentId", "Held", "UpdatedAt")
            VALUES ('global', '00000000-0000-0000-0000-000000000000', '00000000-0000-0000-0000-000000000000', 1, now())
            ON CONFLICT ("Scope", "TenantId", "AgentId") DO UPDATE SET "Held" = 1
            """);
        await using var transaction = await connection.BeginTransactionAsync();
        await ExecuteAsync(connection, """
            SELECT 1 FROM backup_capacity_counters WHERE "Scope" = 'global' FOR UPDATE
            """, transaction);

        try
        {
            Assert.Null(await ClaimAsync(store, agent, T0).WaitAsync(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    });

    [Fact]
    public Task ExpiredUncleanedAttemptFreesTheGlobalFinalSlotForAnotherTenant() => WithIsolatedDatabaseAsync(async kit =>
    {
        var holder = await kit.AddAgentAsync();
        var holderJob = await kit.AddJobAsync(holder);
        var waiting = await kit.AddAgentAsync();
        var waitingJob = await kit.AddJobAsync(waiting);
        var store = kit.Store(Limits(agent: 1, tenant: 1, global: 1));
        await kit.StartRunAsync(store, holderJob, "holder", T0);
        await kit.StartRunAsync(store, waitingJob, "waiting", T0);

        var held = (await ClaimAsync(store, holder, T0))!;
        Assert.Null(await ClaimAsync(store, waiting, T0.AddSeconds(1)));
        Assert.Equal(new Held(1, 1, 1), await HeldAsync(kit.Database, held.Run.TenantId.Value, held.Run.AgentId.Value));
        Assert.NotNull(await ClaimAsync(store, waiting, T0 + Lease));
    });

    [Fact]
    public Task NoCapacityLockIsTakenWhenNoCandidateIsEligible() => WithIsolatedDatabaseAsync(async kit =>
    {
        var agent = await kit.AddAgentAsync();
        var store = kit.Store(Limits(agent: 1));

        await using var connection = await RuntimeSession.OpenPlatformAsync(kit.Database.ConnectionString);
        await using var transaction = await connection.BeginTransactionAsync();
        await ExecuteAsync(connection, $"""
            INSERT INTO backup_capacity_counters ("Scope", "TenantId", "AgentId", "Held", "UpdatedAt")
            VALUES ('tenant', '{agent.TenantId.Value}', '{Guid.Empty}', 0, now()) ON CONFLICT DO NOTHING
            """, transaction);
        await ExecuteAsync(connection, $"""
            SELECT 1 FROM backup_capacity_counters
            WHERE "Scope" = 'tenant' AND "TenantId" = '{agent.TenantId.Value}' AND "AgentId" = '{Guid.Empty}' FOR UPDATE
            """, transaction);

        try
        {
            Assert.Null(await ClaimAsync(store, agent, T0).WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    });

    private static async Task BacklogAsync(BackupStoreHarness kit, StoreAgent agent, int runs)
    {
        var store = kit.Store();
        var job = await kit.AddJobAsync(agent);
        for (var i = 0; i < runs; i++) await kit.StartRunAsync(store, job, $"run-{i}", T0.AddSeconds(i));
    }

    private async Task ExecuteRuntimeAsync(string sql)
    {
        await using var connection = await RuntimeSession.OpenPlatformAsync(fixture.ConnectionString);
        await ExecuteAsync(connection, sql);
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, NpgsqlTransaction? transaction = null)
    {
        await using var command = new NpgsqlCommand(sql, connection) { Transaction = transaction };
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<bool> MarkerAsync(PostgreSqlFixture database, Guid attemptId)
    {
        await using var connection = await RuntimeSession.OpenPlatformAsync(database.ConnectionString);
        return await MarkerAsync(connection, attemptId);
    }

    private static async Task<bool> MarkerAsync(NpgsqlConnection connection, Guid attemptId)
    {
        await using var command = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM backup_capacity_reservations WHERE \"AttemptId\" = @id)", connection);
        command.Parameters.AddWithValue("id", attemptId);
        return (bool)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<Held> HeldAsync(PostgreSqlFixture database, Guid tenantId, Guid agentId)
    {
        await using var connection = await RuntimeSession.OpenPlatformAsync(database.ConnectionString);
        return await HeldAsync(connection, null, tenantId, agentId);
    }

    private static async Task<Held> HeldAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid tenantId, Guid agentId)
    {
        await using var command = new NpgsqlCommand("""
            SELECT (SELECT "Held" FROM backup_capacity_counters WHERE "Scope" = 'global' AND "TenantId" = @none AND "AgentId" = @none),
                   (SELECT "Held" FROM backup_capacity_counters WHERE "Scope" = 'tenant' AND "TenantId" = @tenant AND "AgentId" = @none),
                   (SELECT "Held" FROM backup_capacity_counters WHERE "Scope" = 'agent' AND "TenantId" = @tenant AND "AgentId" = @agent)
            """, connection) { Transaction = transaction };
        command.Parameters.AddWithValue("none", Guid.Empty);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("agent", agentId);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return new Held(reader.IsDBNull(0) ? 0 : reader.GetInt32(0), reader.IsDBNull(1) ? 0 : reader.GetInt32(1), reader.IsDBNull(2) ? 0 : reader.GetInt32(2));
    }

    private sealed record Held(int Global, int Tenant, int Agent);
}
