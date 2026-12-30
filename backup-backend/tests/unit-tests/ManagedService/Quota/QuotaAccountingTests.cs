using BackupPlatform.Domain.Backups;
using BackupPlatform.ManagedService.Quota;

namespace BackupPlatform.UnitTests.ManagedService.Quota;

public sealed class QuotaAccountingTests
{
    private const long Gb = 1_000_000_000;
    private static readonly DateTimeOffset Now = new(2026, 10, 8, 12, 0, 0, TimeSpan.Zero);

    private static ReplicaFact Replica(Guid artifact, BackupReplicaStatus status = BackupReplicaStatus.Available, long size = 2 * Gb) =>
        new(artifact, size, size, status);

    private static long Total(QuotaAccountingMode mode, params ReplicaFact[] replicas)
    {
        var accumulator = new QuotaUsageAccumulator(mode);
        foreach (var replica in replicas)
        {
            accumulator.Add(replica);
        }
        return accumulator.TotalBytes;
    }

    private static QuotaPolicy Policy(QuotaAccountingMode mode) =>
        new(QuotaPolicyId.New(), "test", "Test", mode, 80, 90, true, Now);

    private static ReplicaFact[] ThreeCopiesOfOneArtifact(Guid artifact) =>
    [
        Replica(artifact),
        Replica(artifact),
        Replica(artifact)
    ];

    [Fact]
    public void CanonicalExampleCountsOnceLogicallyAndThreeTimesPhysically()
    {
        var replicas = ThreeCopiesOfOneArtifact(Guid.NewGuid());
        Assert.Equal(2 * Gb, Total(QuotaAccountingMode.LogicalArtifactBytes, replicas));
        Assert.Equal(6 * Gb, Total(QuotaAccountingMode.PhysicalReplicaBytes, replicas));
    }

    [Fact]
    public void LogicalCountsAnArtifactOnceWhateverTheNumberOfCopies()
    {
        var artifact = Guid.NewGuid();
        var copies = Enumerable.Range(0, 25).Select(_ => Replica(artifact)).ToArray();
        Assert.Equal(2 * Gb, Total(QuotaAccountingMode.LogicalArtifactBytes, copies));
        Assert.Equal(50 * Gb, Total(QuotaAccountingMode.PhysicalReplicaBytes, copies));
    }

    [Fact]
    public void LogicalDedupesPerArtifactEvenWhenReplicasOfDifferentArtifactsInterleave()
    {
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var interleaved = new[]
        {
            Replica(a, size: 3 * Gb), Replica(b, size: 5 * Gb), Replica(a, size: 3 * Gb),
            Replica(b, size: 5 * Gb), Replica(a, size: 3 * Gb)
        };
        Assert.Equal(8 * Gb, Total(QuotaAccountingMode.LogicalArtifactBytes, interleaved));
        Assert.Equal(19 * Gb, Total(QuotaAccountingMode.PhysicalReplicaBytes, interleaved));
    }

    [Theory]
    [InlineData(BackupReplicaStatus.Available)]
    [InlineData(BackupReplicaStatus.Deleting)]
    [InlineData(BackupReplicaStatus.DeleteFailed)]
    public void EveryStatusExceptDeletedAndSoftDeletedStillOccupiesStorage(BackupReplicaStatus status)
    {
        var replica = Replica(Guid.NewGuid(), status: status);
        Assert.Equal(2 * Gb, Total(QuotaAccountingMode.LogicalArtifactBytes, replica));
        Assert.Equal(2 * Gb, Total(QuotaAccountingMode.PhysicalReplicaBytes, replica));
    }

    [Theory]
    [InlineData(QuotaAccountingMode.LogicalArtifactBytes)]
    [InlineData(QuotaAccountingMode.PhysicalReplicaBytes)]
    public void ASoftDeletedReplicaCountsNothingSoDeletingReleasesQuotaAtOnce(QuotaAccountingMode mode) =>
        Assert.Equal(0, Total(mode, Replica(Guid.NewGuid(), status: BackupReplicaStatus.DeletePending)));

    [Theory]
    [InlineData(QuotaAccountingMode.LogicalArtifactBytes)]
    [InlineData(QuotaAccountingMode.PhysicalReplicaBytes)]
    public void AnUnverifiedOrphanAwaitingCleanupStillCounts(QuotaAccountingMode mode) =>
        Assert.Equal(2 * Gb, Total(mode, Replica(Guid.NewGuid(), status: BackupReplicaStatus.DeletePending) with { Verified = false }));

    [Theory]
    [InlineData(QuotaAccountingMode.LogicalArtifactBytes)]
    [InlineData(QuotaAccountingMode.PhysicalReplicaBytes)]
    public void ADeletedReplicaCountsNothing(QuotaAccountingMode mode) =>
        Assert.Equal(0, Total(mode, Replica(Guid.NewGuid(), status: BackupReplicaStatus.Deleted)));

    [Fact]
    public void AnArtifactStaysCountedWhileAnyCopyOccupiesStorageAndDropsOnlyWhenTheLastIsDeleted()
    {
        var artifact = Guid.NewGuid();
        var oneGone = new[] { Replica(artifact, BackupReplicaStatus.Deleted), Replica(artifact, BackupReplicaStatus.Deleting) };
        Assert.Equal(2 * Gb, Total(QuotaAccountingMode.LogicalArtifactBytes, oneGone));
        Assert.Equal(2 * Gb, Total(QuotaAccountingMode.PhysicalReplicaBytes, oneGone));

        var allGone = new[] { Replica(artifact, BackupReplicaStatus.Deleted), Replica(artifact, BackupReplicaStatus.Deleted) };
        Assert.Equal(0, Total(QuotaAccountingMode.LogicalArtifactBytes, allGone));
    }

    [Fact]
    public void ADeletedReplicaDoesNotUseUpTheOncePerArtifactSlot()
    {
        var artifact = Guid.NewGuid();
        var deletedFirst = new[] { Replica(artifact, BackupReplicaStatus.Deleted), Replica(artifact) };
        Assert.Equal(2 * Gb, Total(QuotaAccountingMode.LogicalArtifactBytes, deletedFirst));
    }

    [Fact]
    public void PhysicalUsesEachReplicasOwnSize()
    {
        var artifact = Guid.NewGuid();
        var replicas = new[] { new ReplicaFact(artifact, 10, 10, BackupReplicaStatus.Available), new ReplicaFact(artifact, 10, 7, BackupReplicaStatus.Available) };
        Assert.Equal(17, Total(QuotaAccountingMode.PhysicalReplicaBytes, replicas));
        Assert.Equal(10, Total(QuotaAccountingMode.LogicalArtifactBytes, replicas));
    }

    [Theory]
    [InlineData(QuotaAccountingMode.LogicalArtifactBytes)]
    [InlineData(QuotaAccountingMode.PhysicalReplicaBytes)]
    public void ZeroAndNegativeSizesNeverReduceTheTotal(QuotaAccountingMode mode)
    {
        var replicas = new[] { Replica(Guid.NewGuid(), size: 5), Replica(Guid.NewGuid(), size: -100), Replica(Guid.NewGuid(), size: 0) };
        Assert.Equal(5, Total(mode, replicas));
    }

    [Theory]
    [InlineData(QuotaAccountingMode.LogicalArtifactBytes)]
    [InlineData(QuotaAccountingMode.PhysicalReplicaBytes)]
    public void TotalsSaturateAtLongMaxValueInsteadOfOverflowing(QuotaAccountingMode mode)
    {
        var replicas = new[] { Replica(Guid.NewGuid(), size: long.MaxValue), Replica(Guid.NewGuid(), size: long.MaxValue), Replica(Guid.NewGuid(), size: 1) };
        Assert.Equal(long.MaxValue, Total(mode, replicas));
    }

    [Fact]
    public void ANearlyFullTotalSaturatesOnTheNextByte()
    {
        var replicas = new[] { Replica(Guid.NewGuid(), size: long.MaxValue - 1), Replica(Guid.NewGuid(), size: 1), Replica(Guid.NewGuid(), size: 1) };
        Assert.Equal(long.MaxValue, Total(QuotaAccountingMode.LogicalArtifactBytes, replicas));
    }

    [Fact]
    public void AnUndefinedAccountingModeIsRefusedNotCountedAsZero()
    {
        var accumulator = new QuotaUsageAccumulator((QuotaAccountingMode)0);
        Assert.Throws<ArgumentOutOfRangeException>(() => accumulator.Add(Replica(Guid.NewGuid())));
    }

    [Fact]
    public void ContributionIsWhatOneArtifactAddsUnderThePolicy()
    {
        var replicas = ThreeCopiesOfOneArtifact(Guid.NewGuid());
        Assert.Equal(2 * Gb, QuotaAccounting.Contribution(Policy(QuotaAccountingMode.LogicalArtifactBytes), replicas));
        Assert.Equal(6 * Gb, QuotaAccounting.Contribution(Policy(QuotaAccountingMode.PhysicalReplicaBytes), replicas));
        Assert.Equal(0, QuotaAccounting.Contribution(Policy(QuotaAccountingMode.LogicalArtifactBytes), []));
    }

    [Fact]
    public void NewAccumulatorUsesThePolicyAccountingModeAndRejectsNull()
    {
        var accumulator = QuotaAccounting.NewAccumulator(Policy(QuotaAccountingMode.PhysicalReplicaBytes));
        foreach (var replica in ThreeCopiesOfOneArtifact(Guid.NewGuid()))
        {
            accumulator.Add(replica);
        }
        Assert.Equal(6 * Gb, accumulator.TotalBytes);
        Assert.Throws<ArgumentNullException>(() => QuotaAccounting.NewAccumulator(null!));
    }
}
