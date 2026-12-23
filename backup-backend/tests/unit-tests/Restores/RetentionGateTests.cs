using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Restores;

namespace BackupPlatform.UnitTests.Restores;

public sealed class RetentionGateTests
{
    private static readonly Guid Family = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid Fork = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");
    private static readonly DateTimeOffset T0 = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);

    private static RestoreChainMember Full(Guid id, int hour, decimal first, decimal last) => Member(id, BackupTypes.Full, hour, first, last);

    private static RestoreChainMember Log(Guid id, int hour, decimal first, decimal last) => Member(id, BackupTypes.TransactionLog, hour, first, last);

    private static RestoreChainMember Member(Guid id, string type, int hour, decimal first, decimal last) => new()
    {
        ArtifactId = id,
        ChainId = Family,
        AnchorArtifactId = id,
        DatabaseName = "Sales",
        DatabaseFamilyId = Family,
        BackupType = type,
        FirstLsn = first,
        LastLsn = last,
        RecoveryForkId = Fork,
        BackupFinishedAt = T0.AddHours(hour),
        LastValidRestoreTime = T0.AddHours(hour)
    };

    private static RetentionCopy Copy(bool readable = true, bool justifies = true, bool committed = false, bool byUser = false) =>
        new(Guid.NewGuid(), readable, justifies, committed, byUser);

    private static RetentionBackup Backup(RestoreChainMember member, params RetentionCopy[] copies) =>
        new(member.ArtifactId, member.BackupFinishedAt, true, false, copies.Length == 0 ? [Copy()] : copies);

    private static RetentionGate Gate(RetentionBackup[] backups, RestoreChainMember[] members, int keepFromHour = -24) =>
        new(members, backups, T0.AddHours(keepFromHour), T0.AddDays(30));

    private static Guid[] Copies(params RetentionBackup[] backups) => [.. backups.SelectMany(backup => backup.Copies).Select(copy => copy.ReplicaId)];

    [Fact]
    public void Two_logs_covering_the_same_interval_are_not_both_removable()
    {
        RestoreChainMember[] members = [Full(Guid.NewGuid(), 0, 100, 120), Log(Guid.NewGuid(), 2, 120, 130), Log(Guid.NewGuid(), 2, 120, 130), Log(Guid.NewGuid(), 3, 130, 140)];
        var backups = members.Select(member => Backup(member)).ToArray();

        Assert.Single(Gate(backups, members).Approve(Copies(backups[1], backups[2])));
    }

    [Fact]
    public void A_committed_alternative_no_longer_protects_a_second_removal()
    {
        RestoreChainMember[] members = [Full(Guid.NewGuid(), 0, 100, 120), Log(Guid.NewGuid(), 2, 120, 130), Log(Guid.NewGuid(), 2, 120, 130), Log(Guid.NewGuid(), 3, 130, 140)];
        RetentionBackup[] backups = [Backup(members[0]), Backup(members[1], Copy(justifies: false, committed: true)), Backup(members[2]), Backup(members[3])];

        Assert.Empty(Gate(backups, members).Approve(Copies(backups[2])));
    }

    [Fact]
    public void A_chain_is_needed_only_while_the_keep_period_reaches_it()
    {
        RestoreChainMember[] members = [Full(Guid.NewGuid(), 0, 100, 110), Log(Guid.NewGuid(), 1, 110, 120), Full(Guid.NewGuid(), 100, 200, 210)];
        var backups = members.Select(member => Backup(member)).ToArray();

        Assert.Empty(Gate(backups, members).Approve(Copies(backups[0], backups[1])));
        Assert.Equal(2, Gate(backups, members, keepFromHour: 50).Approve(Copies(backups[0], backups[1])).Count);
    }

    [Fact]
    public void The_newest_backup_and_what_it_builds_on_outlive_the_keep_period()
    {
        RestoreChainMember[] members = [Full(Guid.NewGuid(), 0, 100, 110), Log(Guid.NewGuid(), 1, 110, 120)];
        var backups = members.Select(member => Backup(member)).ToArray();

        Assert.Empty(Gate(backups, members, keepFromHour: 500).Approve(Copies(backups)));
    }

    [Fact]
    public void A_user_may_delete_the_newest_backup_without_a_chain_but_retention_may_not()
    {
        var byUser = Copy(byUser: true);
        var automatic = Copy();

        Assert.Single(Gate([new(Guid.NewGuid(), T0, true, false, [byUser])], [], keepFromHour: -24).Approve([byUser.ReplicaId]));
        Assert.Empty(Gate([new(Guid.NewGuid(), T0, true, false, [automatic])], [], keepFromHour: 5).Approve([automatic.ReplicaId]));
    }

    [Fact]
    public void A_user_cannot_delete_a_backup_another_restore_point_needs()
    {
        RestoreChainMember[] members = [Full(Guid.NewGuid(), 0, 100, 110), Log(Guid.NewGuid(), 1, 110, 120)];
        RetentionBackup[] backups = [Backup(members[0], Copy(byUser: true)), Backup(members[1])];

        Assert.Empty(Gate(backups, members).Approve(Copies(backups[0])));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void A_copy_that_cannot_be_read_or_proven_does_not_replace_another(bool readable, bool justifies)
    {
        RestoreChainMember[] members = [Full(Guid.NewGuid(), 0, 100, 110), Log(Guid.NewGuid(), 1, 110, 120)];
        var good = Copy();
        var other = Copy(readable, justifies);
        RetentionBackup[] backups = [Backup(members[0], other, good), Backup(members[1])];

        Assert.Empty(Gate(backups, members).Approve([good.ReplicaId]));
        Assert.Equal([other.ReplicaId], Gate(backups, members).Approve([other.ReplicaId]));
    }

    [Fact]
    public void The_only_copy_inside_the_period_stays_even_when_the_restoring_agent_cannot_read_it()
    {
        RestoreChainMember[] members = [Full(Guid.NewGuid(), 0, 100, 110), Full(Guid.NewGuid(), 5, 200, 210)];
        RetentionBackup[] backups = [Backup(members[0], Copy(readable: false)), Backup(members[1])];

        Assert.Empty(Gate(backups, members).Approve(Copies(backups[0])));
    }

    [Fact]
    public void Copies_asked_to_go_are_still_confirmed_because_one_may_have_to_stand_in_for_another()
    {
        RestoreChainMember[] members = [Full(Guid.NewGuid(), 0, 100, 110)];
        RetentionBackup[] backups = [Backup(members[0], Copy(), Copy())];

        Assert.Equal(Copies(backups).Order(), Gate(backups, members).Witnesses(Copies(backups)).Order());
    }

    [Fact]
    public void A_backup_without_a_chain_is_kept_until_it_leaves_the_period()
    {
        RetentionBackup[] backups =
        [
            new(Guid.NewGuid(), T0, true, false, [Copy()]),
            new(Guid.NewGuid(), T0.AddHours(10), true, false, [Copy()])
        ];

        Assert.Empty(Gate(backups, []).Approve(Copies(backups[0])));
        Assert.Single(Gate(backups, [], keepFromHour: 5).Approve(Copies(backups[0])));
    }
}
