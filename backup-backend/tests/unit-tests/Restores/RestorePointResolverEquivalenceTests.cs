using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Restores;

namespace BackupPlatform.UnitTests.Restores;

public sealed class RestorePointResolverEquivalenceTests
{
    private static readonly Guid Family = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid Fork = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");
    private static readonly Guid OtherFork = Guid.Parse("e902893a-9d22-3c7e-a7b8-d6e313b71d9f");
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Ended_paths_give_the_same_ranges_and_targets_as_whole_paths()
    {
        var ended = 0;
        for (var seed = 0; seed < 5000; seed++)
        {
            var history = History(new Random(seed));
            var now = T0.AddMinutes(100_000);
            var reference = ReferenceRestorePointResolver.Resolve(history, null, now).Paths;
            var actual = RestorePointResolver.Paths(history);
            ended += reference.Sum(path => path.Members.Count) - actual.Sum(path => path.Members.Count);

            Assert.Equal(reference.Count, actual.Count);
            foreach (var (whole, path) in reference.Zip(actual))
            {
                Assert.Equal(whole with { Members = path.Members, MemberCount = path.MemberCount, Points = path.Points, ExcludedRanges = path.ExcludedRanges, Ranges = path.Ranges }, path);
                Assert.Equal(whole.Members.Take(path.Members.Count), path.Members);
                Assert.Equal(whole.Points, path.Points);
                Assert.Equal(whole.ExcludedRanges, path.ExcludedRanges);
                Assert.Equal(ReferenceRestorePointResolver.Segments(whole), path.Ranges);
            }

            foreach (var view in RetentionViews(history))
                Assert.Equal(ReferenceRestorePointResolver.Resolve(view, null, now).Paths.SelectMany(ReferenceRestorePointResolver.Segments),
                    RestorePointResolver.Paths(view).SelectMany(RestorePointResolver.Segments));

            var targets = history.SelectMany(member => new[] { member.ProvenThrough, member.BackupFinishedAt })
                .SelectMany(at => new[] { at.AddSeconds(-1), at, at.AddSeconds(1), at.AddSeconds(30) })
                .Distinct().Select(at => (DateTimeOffset?)at).Append(null);
            foreach (var at in targets)
            {
                var expected = ReferenceRestorePointResolver.Resolve(history, at, now, at is null).Target!;
                var found = RestorePointResolver.Resolve(history, at, now, at is null).Target!;
                Assert.True(expected.Members.SequenceEqual(found.Members), $"seed {seed} target {at:O}: members differ");
                Assert.Equal(expected with { Members = found.Members }, found);
            }
        }
        Assert.True(ended > 2000, $"only {ended} members were left out");
    }

    [Fact]
    public void An_ended_path_is_whole_again_when_the_next_full_can_no_longer_be_restored()
    {
        var older = Member(BackupTypes.Full, 0, 100, 110);
        var first = Member(BackupTypes.TransactionLog, 10, 110, 120);
        var newer = Member(BackupTypes.Full, 20, 120, 120);
        var second = Member(BackupTypes.TransactionLog, 30, 120, 130);
        var third = Member(BackupTypes.TransactionLog, 40, 130, 140);

        var ended = RestorePointResolver.Paths([older, first, newer, second, third]).Single(path => path.AnchorArtifactId == older.ArtifactId);
        var whole = Assert.Single(RestorePointResolver.Paths([older, first, newer with { IsRestorable = false }, second, third]));

        Assert.Equal([older.ArtifactId, first.ArtifactId, second.ArtifactId], ended.Members.Select(member => member.ArtifactId));
        Assert.Equal([older.ArtifactId, first.ArtifactId, second.ArtifactId, third.ArtifactId], whole.Members.Select(member => member.ArtifactId));
        Assert.Equal(whole.LatestAt, ended.LatestAt);
    }

    private static IEnumerable<IReadOnlyList<RestoreChainMember>> RetentionViews(IReadOnlyList<RestoreChainMember> family)
    {
        RestoreChainMember[][] views = [[.. family], .. family.GroupBy(member => member.RecoveryForkId).Select(fork => fork.ToArray())];
        foreach (var view in views)
        {
            yield return view;
            foreach (var full in family.Where(member => member.BackupType == BackupTypes.Full))
                yield return [.. view.Where(member => member.BackupFinishedAt >= full.BackupFinishedAt)];
        }
    }

    private static List<RestoreChainMember> History(Random random)
    {
        var members = new List<RestoreChainMember>();
        var fulls = new List<decimal>();
        var minute = 0;
        decimal lsn = 100;
        var fork = Fork;
        var count = random.Next(2, 24);
        for (var index = 0; index < count; index++)
        {
            if (random.Next(5) != 0) minute += random.Next(1, 20);
            if (random.Next(25) == 0) fork = fork == Fork ? OtherFork : Fork;
            if (random.Next(20) == 0) lsn += 7;
            var kind = index == 0 ? 0 : random.Next(10);
            RestoreChainMember member;
            if (kind <= 1)
            {
                var last = lsn + random.Next(0, 8);
                member = Member(BackupTypes.Full, minute, lsn - random.Next(0, 3), last, fork);
                fulls.Add(member.FirstLsn);
            }
            else if (kind == 2 && fulls.Count > 0)
            {
                var baseLsn = random.Next(4) == 0 ? fulls[random.Next(fulls.Count)] : fulls[^1];
                member = Member(BackupTypes.Differential, minute, baseLsn, lsn + random.Next(0, 6), fork, baseLsn);
            }
            else
            {
                var last = lsn + random.Next(0, 10);
                member = Member(BackupTypes.TransactionLog, minute, lsn - (random.Next(6) == 0 ? random.Next(1, 10) : 0), last, fork);
                lsn = last;
            }
            members.Add(member with
            {
                IsRestorable = random.Next(8) != 0,
                IsCopyOnly = random.Next(30) == 0,
                HasBulkLoggedData = random.Next(12) == 0,
                LastValidRestoreTime = random.Next(8) == 0 ? member.BackupFinishedAt.AddSeconds(-random.Next(1, 600)) : null,
                ChainId = fulls.Count % 3 == 0 ? Family : Fork
            });
        }
        return members;
    }

    private static RestoreChainMember Member(string type, int minute, decimal first, decimal last, Guid? fork = null, decimal? baseLsn = null)
    {
        var id = Guid.NewGuid();
        return new RestoreChainMember
        {
            ArtifactId = id, ChainId = Family, AnchorArtifactId = id, DatabaseName = "Sales", DatabaseFamilyId = Family, BackupType = type,
            FirstLsn = first, LastLsn = last, RecoveryForkId = fork ?? Fork, DifferentialBaseLsn = baseLsn, BackupFinishedAt = T0.AddMinutes(minute)
        };
    }
}
