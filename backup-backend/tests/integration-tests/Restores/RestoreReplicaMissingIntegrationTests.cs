using System.Text.Json;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.Domain.Restores;
using Microsoft.EntityFrameworkCore;
using static BackupPlatform.IntegrationTests.RestoreWorld;

namespace BackupPlatform.IntegrationTests;

public sealed class RestoreReplicaMissingIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static RestoreCompletion MissingReplicaCompletion()
    {
        var resultJson = JsonSerializer.Serialize(new
        {
            preCheck = new[]
            {
                new { checkId = "source.replica", status = "Failed", reasonCode = "replica-missing", message = "The replica no longer exists in storage." }
            }
        });
        return new RestoreCompletion(RestoreStatus.Failed, RestoreAgentFailureCodes.ReplicaUnavailable, RestoreTargetState.NotModified, resultJson);
    }

    [Fact]
    public async Task TheMissingMarkRollsBackWhenTheCompletionFailsToCommitAndCommitsWithIt()
    {
        var world = new RestoreWorld(fixture);
        var seed = await world.SeedCentralAsync();
        var store = world.Store();
        var operation = await world.CreateAsync(seed, store);
        var claim = await RunToAsync(store, seed.Agent, Now.AddSeconds(10));
        var completion = MissingReplicaCompletion();
        var completedAt = Now.AddSeconds(20);
        var name = "reject_missing_" + Guid.NewGuid().ToString("N");
        await fixture.ExecuteAsync($"""
            CREATE FUNCTION {name}() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW."TargetId" = '{operation.Id:D}' AND NEW."Action" = 'restore.completed' THEN
                    RAISE EXCEPTION 'Audit unavailable';
                END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER {name} BEFORE INSERT ON audit_events FOR EACH ROW EXECUTE FUNCTION {name}();
            """);
        try
        {
            await Assert.ThrowsAsync<DbUpdateException>(() => CompleteAsync(store, claim, completedAt, completion));
            Assert.Equal(RestoreStatus.Running, (await world.OperationAsync(operation.Id)).Status);
            var replica = await world.ReplicaAsync(seed.ReplicaId);
            Assert.Equal("Verified", replica.VerificationState);
        }
        finally
        {
            await fixture.ExecuteAsync($"DROP TRIGGER {name} ON audit_events; DROP FUNCTION {name}();");
        }

        Assert.Equal(BackupMutationResult.Accepted, await CompleteAsync(store, claim, completedAt, completion));
        var marked = await world.ReplicaAsync(seed.ReplicaId);
        Assert.Equal("Failed", marked.VerificationState);
        Assert.Equal("ObjectMissing", marked.VerificationMethod);

        Assert.Equal(BackupMutationResult.Accepted, await CompleteAsync(world.Store(), claim, completedAt.AddHours(1), completion));
        var replayed = await world.ReplicaAsync(seed.ReplicaId);
        Assert.Equal("Failed", replayed.VerificationState);
        Assert.Equal("ObjectMissing", replayed.VerificationMethod);
    }

    [Fact]
    public async Task AConflictingCompletionDoesNotMarkTheReplicaMissing()
    {
        var world = new RestoreWorld(fixture);
        var seed = await world.SeedCentralAsync();
        var store = world.Store();
        var operation = await world.CreateAsync(seed, store);
        var claim = await RunToAsync(store, seed.Agent, Now.AddSeconds(10));

        var outcome = await CompleteAsync(store, claim, Now.AddSeconds(20), MissingReplicaCompletion(), Guid.NewGuid());

        Assert.Equal(BackupMutationResult.Conflict, outcome);
        Assert.Equal(RestoreStatus.Running, (await world.OperationAsync(operation.Id)).Status);
        var replica = await world.ReplicaAsync(seed.ReplicaId);
        Assert.Equal("Verified", replica.VerificationState);
    }
}
