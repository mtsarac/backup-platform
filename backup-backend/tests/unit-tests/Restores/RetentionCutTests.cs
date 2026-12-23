using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Restores;

namespace BackupPlatform.UnitTests.Restores;

public sealed class RetentionCutTests
{
    private static readonly Guid Family = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid Fork = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");
    private static readonly Guid OtherFork = Guid.Parse("e902893a-9d22-3c7e-a7b8-d6e313b71d9f");
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private sealed class History
    {
        public List<RetentionBackup> Backups { get; } = [];
        public List<RestoreChainMember> Members { get; } = [];
        public HashSet<Guid> Lost { get; } = [];
        public string Database { get; set; } = "Sales";

        public RetentionBackup Alone(int day, string database = "Sales", bool successful = true) =>
            Add(day, database, null, BackupTypes.Full, successful);

        public RetentionBackup Full(int day, decimal first, decimal last, Guid? fork = null) =>
            Chain(day, BackupTypes.Full, first, last, fork);

        public RetentionBackup Log(int day, decimal first, decimal last, Guid? fork = null) =>
            Chain(day, BackupTypes.TransactionLog, first, last, fork);

        private RetentionBackup Chain(int day, string type, decimal first, decimal last, Guid? fork)
        {
            var backup = Add(day, "Sales", Family, type, true);
            Members.Add(new RestoreChainMember
            {
                ArtifactId = backup.ArtifactId, ChainId = Family, AnchorArtifactId = backup.ArtifactId, DatabaseName = "Sales",
                DatabaseFamilyId = Family, BackupType = type, FirstLsn = first, LastLsn = last, RecoveryForkId = fork ?? Fork,
                BackupFinishedAt = backup.FinishedAt
            });
            return backup;
        }

        private RetentionBackup Add(int day, string database, Guid? family, string type, bool successful)
        {
            var backup = new RetentionBackup(Guid.NewGuid(), database, family, type, T0.AddDays(day), T0.AddDays(day), successful,
                [new RetentionCopy(Guid.NewGuid(), true, false)]);
            Backups.Add(backup);
            return backup;
        }

        public RetentionCut Cut() => new(Backups, Members, Database,
            copy => Task.FromResult(!Lost.Contains(Backups.Single(backup => backup.Copies.Any(item => item.ReplicaId == copy.ReplicaId)).ArtifactId)));

        public async Task<RetentionBackup[]> ExpiredAsync(int dueDay)
        {
            var expired = await Cut().ExpiredAsync(T0.AddDays(dueDay));
            return [.. Backups.Where(backup => backup.Copies.Any(copy => expired.Contains(copy.ReplicaId)))];
        }
    }

    [Fact]
    public async Task Two_lost_newest_objects_keep_the_newest_one_that_is_still_there()
    {
        var history = new History();
        var oldest = history.Alone(1);
        var kept = history.Alone(2);
        history.Lost.Add(history.Alone(3).ArtifactId);
        history.Lost.Add(history.Alone(4).ArtifactId);

        Assert.Equal([oldest], await history.ExpiredAsync(30));
        Assert.DoesNotContain(kept, await history.ExpiredAsync(30));
    }

    [Fact]
    public async Task Nothing_is_deleted_when_no_backup_of_the_job_can_be_confirmed()
    {
        var history = new History();
        history.Lost.Add(history.Alone(1).ArtifactId);
        history.Lost.Add(history.Alone(2).ArtifactId);

        Assert.Empty(await history.ExpiredAsync(30));
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    public async Task A_stand_alone_backup_exactly_at_the_cutoff_is_kept(int dueDay, int expired)
    {
        var history = new History();
        history.Alone(1);
        history.Alone(2);
        history.Alone(10);

        Assert.Equal(expired, (await history.ExpiredAsync(dueDay)).Length);
    }

    [Fact]
    public async Task The_full_exactly_at_the_cutoff_is_the_anchor_and_one_after_it_is_not()
    {
        var history = new History();
        var first = history.Full(1, 100, 110);
        var second = history.Full(5, 200, 210);
        history.Full(9, 300, 310);

        Assert.Equal([first], await history.ExpiredAsync(5));
        Assert.Empty(await history.ExpiredAsync(4));
        Assert.DoesNotContain(second, await history.ExpiredAsync(8));
    }

    [Fact]
    public async Task A_lost_anchor_falls_back_to_the_older_full()
    {
        var history = new History();
        var oldest = history.Full(1, 100, 110);
        history.Log(2, 110, 200);
        var older = history.Full(3, 200, 210);
        history.Log(4, 210, 300);
        var lost = history.Full(5, 300, 310);
        history.Log(20, 310, 400);
        history.Lost.Add(lost.ArtifactId);

        var expired = await history.ExpiredAsync(10);

        Assert.Contains(oldest, expired);
        Assert.DoesNotContain(older, expired);
    }

    [Fact]
    public async Task A_full_on_another_fork_over_the_same_time_does_not_replace_the_old_one()
    {
        var history = new History();
        history.Full(1, 100, 110);
        history.Log(12, 110, 200);
        history.Full(5, 100, 110, OtherFork);
        history.Log(13, 110, 200, OtherFork);

        Assert.Empty(await history.ExpiredAsync(10));
    }

    [Fact]
    public async Task A_log_that_ends_past_the_full_and_finished_before_it_holds_the_cut_only_until_the_next_full()
    {
        var history = new History();
        var first = history.Full(1, 100, 110);
        history.Log(2, 110, 200);
        history.Full(3, 210, 220);
        history.Log(4, 200, 215);

        Assert.DoesNotContain(first, await history.ExpiredAsync(10));
    }

    [Fact]
    public async Task The_database_of_the_job_keeps_its_last_backup_however_long_it_has_been_failing()
    {
        var history = new History { Database = "Orders" };
        var older = history.Alone(1, "Orders");
        var last = history.Alone(2, "Orders");
        history.Alone(200, "Orders", successful: false);
        history.Alone(300, "Orders", successful: false);

        var expired = await history.ExpiredAsync(250);

        Assert.Contains(older, expired);
        Assert.DoesNotContain(last, expired);
    }

    [Fact]
    public async Task The_backups_of_a_database_the_job_no_longer_holds_expire_normally()
    {
        var history = new History { Database = "Orders" };
        var removed = new[] { history.Alone(1), history.Alone(2) };
        history.Alone(100, "Orders");

        Assert.Equal(removed, await history.ExpiredAsync(50));
    }

    [Fact]
    public async Task The_newest_backup_of_the_job_stays_even_when_its_database_was_replaced()
    {
        var history = new History { Database = "Orders" };
        var older = history.Alone(1);
        var newest = history.Alone(2);

        Assert.Equal([older], await history.ExpiredAsync(50));
        Assert.DoesNotContain(newest, await history.ExpiredAsync(50));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task A_copy_only_an_agent_holds_justifies_deleting_only_in_its_own_destination(bool sameDestination, bool kept)
    {
        var history = new History();
        var old = history.Alone(1);
        var anchor = history.Alone(2);
        history.Backups[0] = old with { Copies = [new RetentionCopy(Guid.NewGuid(), true, false, sameDestination ? "a/local/one" : "a/local/old", false)] };
        history.Backups[1] = anchor with { Copies = [new RetentionCopy(Guid.NewGuid(), true, false, "a/local/one")] };

        Assert.Equal(kept, (await history.ExpiredAsync(30)).Length == 0);
    }

    [Fact]
    public async Task Manual_deletion_is_refused_only_while_a_later_backup_needs_it()
    {
        var history = new History();
        var full = history.Full(1, 100, 110);
        var log = history.Log(2, 110, 200);

        Assert.True(await history.Cut().IsNeededByLaterBackupAsync(full.ArtifactId));
        Assert.False(await history.Cut().IsNeededByLaterBackupAsync(log.ArtifactId));

        var next = history.Full(3, 200, 210);
        history.Log(4, 210, 300);

        Assert.False(await history.Cut().IsNeededByLaterBackupAsync(log.ArtifactId));
        Assert.True(await history.Cut().IsNeededByLaterBackupAsync(next.ArtifactId));
    }

    [Fact]
    public async Task A_single_full_may_be_deleted_by_hand()
    {
        var history = new History();
        var only = history.Full(1, 100, 110);

        Assert.False(await history.Cut().IsNeededByLaterBackupAsync(only.ArtifactId));
    }

    [Fact]
    public async Task An_unconfirmed_next_full_does_not_release_the_logs_before_it()
    {
        var history = new History();
        history.Full(1, 100, 110);
        var log = history.Log(2, 110, 200);
        history.Lost.Add(history.Full(3, 200, 210).ArtifactId);
        history.Log(4, 210, 300);

        Assert.True(await history.Cut().IsNeededByLaterBackupAsync(log.ArtifactId));
    }
}
