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

        public RetentionBackup Differential(int day, RetentionBackup baseFull, decimal last) =>
            Chain(day, BackupTypes.Differential, baseFull.FirstLsn, last, baseFull.ForkId, baseFull.FirstLsn);

        private RetentionBackup Chain(int day, string type, decimal first, decimal last, Guid? fork, decimal? baseLsn = null)
        {
            var backup = Add(day, "Sales", Family, type, true) with { ForkId = fork ?? Fork, FirstLsn = first, LastLsn = last, DifferentialBaseLsn = baseLsn };
            Backups[^1] = backup;
            Members.Add(new RestoreChainMember
            {
                ArtifactId = backup.ArtifactId, ChainId = Family, AnchorArtifactId = backup.ArtifactId, DatabaseName = "Sales",
                DatabaseFamilyId = Family, BackupType = type, FirstLsn = first, LastLsn = last, RecoveryForkId = fork ?? Fork, DifferentialBaseLsn = baseLsn,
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

        public void Unreadable(RetentionBackup backup)
        {
            var index = Backups.IndexOf(backup);
            Backups[index] = backup with { Copies = [.. backup.Copies.Select(copy => copy with { Evidence = false })] };
            var member = Members.FindIndex(item => item.ArtifactId == backup.ArtifactId);
            Members[member] = Members[member] with { IsRestorable = false };
        }

        public void Keep(RetentionBackup backup) => Change(backup, item => item with { KeptByCustomer = true });

        public void DeleteByHand(RetentionBackup backup) =>
            Change(backup, item => item with { Copies = [.. item.Copies.Select(copy => copy with { Evidence = false, Going = true })] });

        private void Change(RetentionBackup backup, Func<RetentionBackup, RetentionBackup> change)
        {
            var index = Backups.FindIndex(item => item.ArtifactId == backup.ArtifactId);
            Backups[index] = change(Backups[index]);
        }

        public RetentionCut Cut() => new(Backups, Members, Database,
            copy => Task.FromResult(!Lost.Contains(Backups.Single(backup => backup.Copies.Any(item => item.ReplicaId == copy.ReplicaId)).ArtifactId)));

        public async Task<RetentionBackup[]> ExpiredAsync(int dueDay)
        {
            var expired = await Cut().ExpiredAsync(T0.AddDays(dueDay));
            return [.. Backups.Where(backup => backup.Copies.Any(copy => expired.Contains(copy.ReplicaId)))];
        }
    }

    private sealed record KeptHistory(History History, RetentionBackup OldFull, RetentionBackup Full, RetentionBackup EarlyLog,
        RetentionBackup Differential, RetentionBackup Log, RetentionBackup KeptLog, RetentionBackup LaterLog);

    private static KeptHistory BuildKeptHistory()
    {
        var history = new History();
        var oldFull = history.Full(0, 10m, 20m);
        history.Log(1, 20m, 30m);
        var full = history.Full(2, 100m, 110m);
        var earlyLog = history.Log(3, 110m, 120m);
        var differential = history.Differential(4, full, 125m);
        var log = history.Log(5, 120m, 130m);
        var keptLog = history.Log(6, 130m, 140m);
        var laterLog = history.Log(7, 140m, 150m);
        history.Full(8, 200m, 210m);
        history.Log(9, 210m, 220m);
        return new(history, oldFull, full, earlyLog, differential, log, keptLog, laterLog);
    }

    [Fact]
    public async Task A_kept_log_keeps_its_full_differential_and_logs_and_nothing_else()
    {
        var seed = BuildKeptHistory();
        seed.History.Keep(seed.KeptLog);

        var expired = await seed.History.ExpiredAsync(30);

        Assert.Equal(seed.History.Backups.Take(2).Append(seed.EarlyLog).Append(seed.LaterLog).Select(backup => backup.ArtifactId),
            expired.Select(backup => backup.ArtifactId));
    }

    [Fact]
    public async Task A_kept_differential_keeps_only_its_full()
    {
        var seed = BuildKeptHistory();
        seed.History.Keep(seed.Differential);

        var expired = await seed.History.ExpiredAsync(30);

        Assert.DoesNotContain(expired, backup => backup.ArtifactId == seed.Full.ArtifactId || backup.ArtifactId == seed.Differential.ArtifactId);
        Assert.Contains(expired, backup => backup.ArtifactId == seed.Log.ArtifactId);
        Assert.Contains(expired, backup => backup.ArtifactId == seed.OldFull.ArtifactId);
    }

    [Fact]
    public async Task A_kept_backup_that_is_deleted_by_hand_protects_nothing()
    {
        var seed = BuildKeptHistory();
        seed.History.Keep(seed.KeptLog);
        seed.History.DeleteByHand(seed.KeptLog);

        var expired = await seed.History.ExpiredAsync(30);

        Assert.Contains(expired, backup => backup.ArtifactId == seed.Full.ArtifactId);
        Assert.Contains(expired, backup => backup.ArtifactId == seed.Differential.ArtifactId);
        Assert.Contains(expired, backup => backup.ArtifactId == seed.Log.ArtifactId);
    }

    [Fact]
    public async Task A_kept_log_keeps_both_ways_while_its_differential_cannot_be_read()
    {
        var seed = BuildKeptHistory();
        seed.History.Keep(seed.KeptLog);
        seed.History.Unreadable(seed.Differential);

        var expired = await seed.History.ExpiredAsync(30);

        Assert.DoesNotContain(expired, backup => backup.ArtifactId == seed.Differential.ArtifactId || backup.ArtifactId == seed.EarlyLog.ArtifactId
            || backup.ArtifactId == seed.Log.ArtifactId || backup.ArtifactId == seed.Full.ArtifactId);
        Assert.Contains(expired, backup => backup.ArtifactId == seed.LaterLog.ArtifactId);
    }

    [Fact]
    public async Task A_chain_with_an_unreadable_copy_is_kept_until_the_keep_period_has_passed_its_end()
    {
        var history = new History();
        var oldest = history.Full(0, 100m, 120m);
        history.Full(10, 110m, 115m, OtherFork);
        history.Unreadable(history.Log(20, 120m, 130m));
        history.Log(30, 130m, 140m);

        Assert.DoesNotContain(oldest, await history.ExpiredAsync(15));

        history.Full(40, 140m, 150m);
        Assert.Contains(oldest, await history.ExpiredAsync(35));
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
    public async Task A_full_with_a_crossing_log_keeps_the_older_anchor_until_the_next_clean_full()
    {
        var history = new History();
        var first = history.Full(1, 90, 100);
        history.Log(2, 100, 150);
        history.Log(3, 150, 205);
        var crossed = history.Full(4, 190, 200);
        history.Log(5, 205, 250);

        Assert.DoesNotContain(first, await history.ExpiredAsync(6));

        history.Full(7, 290, 300);
        history.Log(8, 250, 350);

        var expired = await history.ExpiredAsync(9);

        Assert.Contains(first, expired);
        Assert.Contains(crossed, expired);
    }

    [Fact]
    public async Task A_differential_that_needs_an_older_full_keeps_that_full()
    {
        var history = new History();
        var older = history.Full(1, 100, 110);
        history.Log(2, 110, 200);
        history.Full(3, 200, 210);
        history.Differential(4, older, 250);
        history.Log(20, 210, 300);

        Assert.DoesNotContain(older, await history.ExpiredAsync(10));
    }

    [Fact]
    public async Task A_log_of_another_fork_cannot_hide_the_range_only_the_old_full_restores()
    {
        var history = new History();
        var old = history.Full(1, 100, 110);
        history.Full(4, 100, 110, OtherFork);
        history.Log(5, 110, 200, OtherFork);
        history.Log(6, 110, 200);

        Assert.DoesNotContain(old, await history.ExpiredAsync(4));
    }

    [Fact]
    public async Task Manual_deletion_looks_for_dependents_on_the_fork_of_the_backup()
    {
        var history = new History();
        var full = history.Full(1, 100, 110);
        history.Full(2, 100, 110, OtherFork);
        history.Log(3, 110, 200);

        Assert.True(await history.Cut().IsNeededByLaterBackupAsync(full.ArtifactId));
    }

    [Fact]
    public async Task Manual_deletion_keeps_the_base_of_a_later_differential()
    {
        var history = new History();
        var full = history.Full(1, 100, 110);
        history.Full(2, 200, 210);
        history.Differential(3, full, 250);

        Assert.True(await history.Cut().IsNeededByLaterBackupAsync(full.ArtifactId));
    }

    [Fact]
    public async Task Manual_deletion_orders_backups_with_the_same_finish_time_by_lsn()
    {
        var history = new History();
        var first = history.Log(1, 100, 150);
        history.Log(1, 150, 200);

        Assert.True(await history.Cut().IsNeededByLaterBackupAsync(first.ArtifactId));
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

    [Fact]
    public async Task A_log_and_a_differential_of_the_same_second_as_the_anchor_are_kept()
    {
        var history = new History();
        var older = history.Full(1, 100, 110);
        var anchor = history.Full(3, 200, 210);
        history.Log(3, 110, 220);
        history.Differential(3, anchor, 230);

        Assert.Equal([older], await history.ExpiredAsync(10));
    }

    [Fact]
    public async Task The_older_chain_stays_whole_as_soon_as_the_next_full_can_no_longer_be_restored()
    {
        var history = new History();
        var older = history.Full(1, 100, 110);
        var log = history.Log(2, 110, 200);
        var newer = history.Full(3, 200, 210);
        history.Log(4, 210, 300);

        Assert.Equal([older, log], await history.ExpiredAsync(10));

        var index = history.Members.FindIndex(member => member.ArtifactId == newer.ArtifactId);
        history.Members[index] = history.Members[index] with { IsRestorable = false };
        history.Lost.Add(newer.ArtifactId);

        Assert.Empty(await history.ExpiredAsync(10));
    }

    [Fact]
    public async Task The_way_to_a_time_before_a_differential_is_kept()
    {
        var history = new History();
        var older = history.Full(1, 100, 110);
        var full = history.Full(2, 200, 210);
        history.Log(3, 210, 250);
        history.Differential(6, full, 300);
        history.Log(8, 250, 400);

        Assert.Equal([older], await history.ExpiredAsync(5));
    }

    [Fact]
    public async Task The_newest_successful_backup_without_skipped_files_is_protected_too()
    {
        var history = new History();
        var oldest = history.Alone(1);
        history.Alone(2);
        history.Backups[^1] = history.Backups[^1] with { Complete = true };
        history.Alone(3);
        history.Backups[^1] = history.Backups[^1] with { Complete = false };

        Assert.Equal([oldest], await history.ExpiredAsync(10));
    }
    [Fact]
    public async Task A_complete_backup_of_a_different_source_does_not_stay_protected()
    {
        var history = new History { Database = "New" };
        var oldComplete = history.Alone(1, "Old");
        history.Backups[^1] = history.Backups[^1] with { Complete = true };
        var olderNew = history.Alone(2, "New");
        history.Backups[^1] = history.Backups[^1] with { Complete = false };
        history.Alone(3, "New");
        history.Backups[^1] = history.Backups[^1] with { Complete = false };

        Assert.Equal([oldComplete.ArtifactId, olderNew.ArtifactId], (await history.ExpiredAsync(10)).Select(backup => backup.ArtifactId).ToArray());
    }
}
