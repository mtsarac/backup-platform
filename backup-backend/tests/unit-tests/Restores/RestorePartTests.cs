using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using static BackupPlatform.UnitTests.RestoreFixtures;

namespace BackupPlatform.UnitTests;

public sealed class RestorePartTests
{
    [Fact]
    public void AFullRestoreQueuesOnePartAndKeepsRequestedAndEffectiveTimesSeparate()
    {
        var requested = Now;
        var effective = Now.AddMinutes(5);
        var operation = new RestoreOperation(Guid.NewGuid(), TenantId.New(), Guid.NewGuid(), Guid.NewGuid(), RestoreSourceAccess.CentralStorage, AgentId.New(), Target(),
            "Sales", RestoreMode.NewDatabase, false, null, "key", "fp", null, Now, requestedTargetTime: requested, effectiveTargetTime: effective);

        var part = operation.QueuePart(Guid.NewGuid(), BackupTypes.Full, Now);

        Assert.Single(operation.Parts);
        Assert.Equal(1, part.Ordinal);
        Assert.Equal(operation.ArtifactId, part.ArtifactId);
        Assert.Equal(operation.ReplicaId, part.ReplicaId);
        Assert.Equal(BackupTypes.Full, part.BackupType);
        Assert.Equal(RestorePartOutcome.Pending, part.Outcome);
        Assert.Null(part.CompletedAt);
        Assert.Equal(requested, operation.RequestedTargetTime);
        Assert.Equal(effective, operation.EffectiveTargetTime);
        Assert.NotEqual(operation.RequestedTargetTime, operation.EffectiveTargetTime);
    }

    [Fact]
    public void AFinishedOnePartRestoreEndsThePartAppliedWithAnOnlineTarget()
    {
        var operation = Queued();
        var part = operation.QueuePart(Guid.NewGuid(), BackupTypes.Full, Now);

        var token = Begin(operation);
        operation.Complete(token, Now.AddSeconds(1), Success());

        Assert.Equal(RestoreTargetState.Online, operation.TargetState);
        Assert.Equal(RestorePartOutcome.Applied, part.Outcome);
        Assert.Equal(Now.AddSeconds(1), part.CompletedAt);
    }

    [Fact]
    public void ACancelledPendingRestoreEndsItsPartAsCancelled()
    {
        var operation = Queued();
        var part = operation.QueuePart(Guid.NewGuid(), BackupTypes.Full, Now);

        operation.RequestCancellation(Now.AddSeconds(1));

        Assert.Equal(RestorePartOutcome.Cancelled, part.Outcome);
        Assert.Equal(Now.AddSeconds(1), part.CompletedAt);
    }

    [Fact]
    public void AReplicaFallbackMovesThePendingPartToTheChosenReplica()
    {
        var operation = Queued();
        var part = operation.QueuePart(Guid.NewGuid(), BackupTypes.Full, Now);
        var artifact = new BackupArtifact(operation.ArtifactId, operation.TenantId, Guid.NewGuid(), 1000, Hash, Hash, "sha256", Now.AddDays(-1), "{}", "{}");
        var replica = AddTo(artifact, CentralReplica(artifact));

        operation.SwitchReplica(replica, RestoreSourceAccess.CentralStorage);

        Assert.Equal(replica.Id, operation.ReplicaId);
        Assert.Equal(replica.Id, part.ReplicaId);
    }
}
