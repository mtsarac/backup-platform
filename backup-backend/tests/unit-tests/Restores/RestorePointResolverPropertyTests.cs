using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Restores;

namespace BackupPlatform.UnitTests.Restores;

public sealed class RestorePointResolverPropertyTests
{
    private static readonly int Histories = int.TryParse(Environment.GetEnvironmentVariable("RESTORE_HISTORIES"), out var count) ? count : 1500;
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly Guid Family = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid Fork = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");
    private static readonly Guid[] Families =
    [
        Guid.Parse("11111111-1111-4111-8111-111111111111"),
        Guid.Parse("22222222-2222-4222-8222-222222222222"),
        Guid.Parse("33333333-3333-4333-8333-333333333333")
    ];
    private static readonly Guid[] Forks =
    [
        Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"),
        Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb"),
        Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc")
    ];

    private sealed record Scenario(int Seed, string CurrentDatabase, DateTimeOffset Now, List<RestoreChainMember> Members,
        List<RetentionBackup> Backups, HashSet<Guid> LostReplicas, DateTimeOffset[] Cutoffs);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generated_histories_keep_one_coverage(bool olderLastValidTimes)
    {
        for (var seed = 300_000; seed < 300_000 + Histories; seed++) await CheckAsync(Generate(seed, olderLastValidTimes));
    }

    [Theory]
    [InlineData(104009)]
    [InlineData(200196)]
    [InlineData(300028)]
    [InlineData(302946)]
    [InlineData(400064)]
    public async Task A_history_that_failed_in_review_keeps_one_coverage(int seed)
    {
        await CheckAsync(Generate(seed, false));
        await CheckAsync(Generate(seed, true));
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

    private static async Task CheckAsync(Scenario scenario)
    {
        var members = scenario.Members;
        var paths = RestorePointResolver.Paths(members);
        var segments = paths.SelectMany(RestorePointResolver.Segments).ToArray();
        var reference = Reference(members);

        var times = members.SelectMany(member => new[] { member.BackupFinishedAt, member.ProvenThrough }).Distinct().OrderBy(at => at).ToArray();
        var targets = times.SelectMany(at => new[] { at.AddSeconds(-1), at, at.AddSeconds(1) })
            .Concat(times.Zip(times.Skip(1), (from, to) => from + (to - from) / 2)).Distinct().Where(at => at <= scenario.Now);
        foreach (var at in targets)
        {
            var resolution = RestorePointResolver.Resolve(members, at, scenario.Now);
            var listed = segments.Any(range => at >= range.EarliestAt && at <= range.LatestAt);
            Assert.True(listed == resolution.Target!.IsCovered, $"seed {scenario.Seed} at {at:O}: listed {listed}, resolved {!listed}");
            var expected = at <= scenario.Now && reference.Any(range => at >= range.EarliestAt && at <= range.LatestAt);
            Assert.True(expected == listed, $"seed {scenario.Seed} at {at:O}: reference {expected}, resolver {listed}");
            if (listed) Assert.True(RestorePlanValidator.Check(resolution, members).IsValid, $"seed {scenario.Seed} at {at:O}: invalid plan");
        }

        foreach (var path in paths)
        {
            var whole = RestorePointResolver.Paths([.. members.Where(member => member.BackupType != BackupTypes.Full || member.ArtifactId == path.AnchorArtifactId)])
                .Single(candidate => candidate.AnchorArtifactId == path.AnchorArtifactId);
            Assert.True(whole.Ranges.SequenceEqual(path.Ranges), $"seed {scenario.Seed}: ended and whole path differ");
        }

        foreach (var due in scenario.Cutoffs)
        {
            var expired = await new RetentionCut(scenario.Backups, members, scenario.CurrentDatabase,
                copy => Task.FromResult(!scenario.LostReplicas.Contains(copy.ReplicaId))).ExpiredAsync(due);
            var gone = scenario.Backups.Where(backup => backup.Copies.Any() && backup.Copies.All(copy => expired.Contains(copy.ReplicaId)))
                .Select(backup => backup.ArtifactId).ToHashSet();
            var after = Reference(members.Where(member => !gone.Contains(member.ArtifactId)));
            foreach (var range in reference.Where(range => range.LatestAt >= due))
            {
                var from = range.EarliestAt > due ? range.EarliestAt : due;
                Assert.True(Covers(after, from, range.LatestAt), $"seed {scenario.Seed} due {due:O}: retention lost {from:O} to {range.LatestAt:O}");
            }
            var present = scenario.Backups.Where(backup => backup.Copies.Any(copy => !copy.Going)).Select(backup => backup.ArtifactId).ToHashSet();
            var readableAgain = members.Select(member => member with { IsRestorable = present.Contains(member.ArtifactId) }).ToArray();
            var later = Reference(readableAgain.Where(member => !gone.Contains(member.ArtifactId)));
            foreach (var range in Reference(readableAgain).Where(range => range.LatestAt >= due))
            {
                var from = range.EarliestAt > due ? range.EarliestAt : due;
                Assert.True(Covers(later, from, range.LatestAt), $"seed {scenario.Seed} due {due:O}: retention lost unreadable {from:O} to {range.LatestAt:O}");
            }
        }
    }

    private static List<RestorePointRange> Reference(IEnumerable<RestoreChainMember> members)
    {
        var ranges = new List<RestorePointRange>();
        foreach (var family in members.Where(member => member.IsRestorable).GroupBy(member => member.DatabaseFamilyId))
        {
            var ordered = family.OrderBy(member => member.BackupFinishedAt).ThenBy(member => member.LastLsn)
                .ThenBy(member => member.FirstLsn).ThenBy(member => member.ArtifactId).ToList();
            foreach (var full in ordered.Where(member => member.BackupType == BackupTypes.Full && !member.IsCopyOnly))
            {
                var later = ordered.Where(member => member.BackupFinishedAt >= full.BackupFinishedAt).ToList();
                var differentials = later.Where(member => member.BackupType == BackupTypes.Differential && member.DifferentialBaseLsn == full.FirstLsn);
                foreach (var differential in differentials.Prepend(null))
                {
                    var lsn = Math.Max(full.LastLsn, differential?.LastLsn ?? 0);
                    var fork = differential?.RecoveryForkId ?? full.RecoveryForkId;
                    var reached = full.BackupFinishedAt;
                    if (differential?.ProvenThrough > reached) reached = differential.ProvenThrough;
                    ranges.Add(new(reached, reached));
                    foreach (var log in later.Where(member => member.BackupType == BackupTypes.TransactionLog))
                    {
                        if (log.RecoveryForkId != fork || log.FirstLsn > lsn || log.LastLsn <= lsn) continue;
                        lsn = log.LastLsn;
                        if (log.ProvenThrough < reached) continue;
                        ranges.Add(new(log.HasBulkLoggedData ? log.ProvenThrough : reached, log.ProvenThrough));
                        reached = log.ProvenThrough;
                    }
                }
            }
        }
        return ranges;
    }

    private static bool Covers(IEnumerable<RestorePointRange> ranges, DateTimeOffset from, DateTimeOffset to)
    {
        var reach = from;
        var found = false;
        foreach (var range in ranges.OrderBy(range => range.EarliestAt))
        {
            if (range.EarliestAt > reach) break;
            if (range.LatestAt < reach) continue;
            reach = range.LatestAt;
            found = true;
        }
        return found && reach >= to;
    }

    private static Scenario Generate(int seed, bool allowBackwardsLvrt)
    {
        var rng = new Random(seed);
        var familyCount = rng.Next(1, 4);
        var members = new List<RestoreChainMember>();
        var backups = new List<RetentionBackup>();
        var lost = new HashSet<Guid>();

        var currentDb = "Db0";
        var maxSec = 0;

        for (var f = 0; f < familyCount; f++)
        {
            var familyId = Families[f];
            var dbName = $"Db{f}";
            var sec = rng.Next(0, 120);
            var lastProvenSec = sec;
            decimal lsn = 1000 + f * 10_000;
            var forkIdx = 0;
            var fulls = new List<(decimal FirstLsn, Guid ForkId, Guid ChainId, Guid ArtifactId)>();
            var count = rng.Next(3, 22);
            var activeChainId = Guid.NewGuid();
            var chainBroken = false;
            string? brokenReason = null;

            for (var k = 0; k < count; k++)
            {
                if (k > 0 && rng.Next(5) != 0) sec += rng.Next(1, 600);
                if (k > 0 && rng.Next(18) == 0) forkIdx = rng.Next(Forks.Length);
                var fork = Forks[forkIdx];
                if (k > 0 && rng.Next(15) == 0) lsn += rng.Next(5, 30);

                var kindRoll = k == 0 ? 0 : rng.Next(12);
                string type;
                decimal firstLsn;
                decimal lastLsn;
                decimal? diffBase = null;
                Guid chainId;
                Guid anchorId;
                var artifactId = Guid.NewGuid();

                if (kindRoll <= 2)
                {
                    type = BackupTypes.Full;
                    firstLsn = lsn - rng.Next(0, 4);
                    lastLsn = Math.Max(firstLsn, lsn + rng.Next(0, 10));
                    activeChainId = Guid.NewGuid();
                    chainBroken = rng.Next(15) == 0;
                    brokenReason = chainBroken ? "external-full" : null;
                    chainId = activeChainId;
                    anchorId = artifactId;
                    fulls.Add((firstLsn, fork, chainId, artifactId));
                }
                else if (kindRoll <= 4 && fulls.Count > 0)
                {
                    type = BackupTypes.Differential;
                    var picked = rng.Next(3) == 0 ? fulls[rng.Next(fulls.Count)] : fulls[^1];
                    diffBase = picked.FirstLsn;
                    firstLsn = diffBase.Value;
                    var delta = rng.Next(0, 10);
                    lastLsn = Math.Max(firstLsn, lsn + delta);
                    chainId = picked.ChainId;
                    anchorId = picked.ArtifactId;
                }
                else
                {
                    type = BackupTypes.TransactionLog;
                    firstLsn = Math.Max(1, lsn - (rng.Next(6) == 0 ? rng.Next(1, 12) : 0));
                    lastLsn = firstLsn + rng.Next(0, 15);
                    lsn = Math.Max(lsn, lastLsn);
                    chainId = fulls.Count > 0 ? fulls[^1].ChainId : activeChainId;
                    anchorId = fulls.Count > 0 ? fulls[^1].ArtifactId : artifactId;
                }

                var finishedAt = T0.AddSeconds(sec);
                DateTimeOffset? lvrt = null;
                if (allowBackwardsLvrt)
                {
                    lvrt = rng.Next(7) switch
                    {
                        0 => finishedAt.AddSeconds(-rng.Next(1, 400)),
                        1 => finishedAt,
                        _ => null
                    };
                }
                else
                {
                    if (rng.Next(4) == 0 && sec > lastProvenSec)
                        lvrt = T0.AddSeconds(rng.Next(lastProvenSec, sec + 1));
                    else if (rng.Next(4) == 0)
                        lvrt = finishedAt;
                }

                var proven = RestoreChainMember.ProvenEnd(finishedAt, lvrt);
                lastProvenSec = (int)(proven - T0).TotalSeconds;

                var isCopyOnly = type != BackupTypes.Differential && rng.Next(20) == 0;
                var bulkLogged = type == BackupTypes.TransactionLog && rng.Next(10) == 0;

                var replicaId = Guid.NewGuid();
                var copyRoll = rng.Next(12);
                bool verified = copyRoll != 0;
                bool going = copyRoll == 1;
                bool missing = copyRoll == 2;
                bool evidence = verified && !going && copyRoll != 3;
                if (missing) lost.Add(replicaId);

                var copies = new List<RetentionCopy>();
                if (verified)
                {
                    var agentDest = rng.Next(5) == 0 ? "agent-1/local/default" : null;
                    copies.Add(new RetentionCopy(replicaId, evidence, going, agentDest, true));
                }

                var isRestorable = evidence;
                var isDownloadable = !isRestorable && rng.Next(5) == 0;
                var recoveryModel = "Full";

                members.Add(new RestoreChainMember
                {
                    ArtifactId = artifactId,
                    ChainId = chainId,
                    AnchorArtifactId = anchorId,
                    DatabaseName = dbName,
                    DatabaseFamilyId = familyId,
                    BackupType = type,
                    FirstLsn = firstLsn,
                    LastLsn = lastLsn,
                    DifferentialBaseLsn = diffBase,
                    RecoveryForkId = fork,
                    BackupFinishedAt = finishedAt,
                    LastValidRestoreTime = lvrt,
                    HasBulkLoggedData = bulkLogged,
                    IsCopyOnly = isCopyOnly,
                    IsRestorable = isRestorable,
                    IsDownloadable = isDownloadable,
                    AdmissionState = chainBroken ? BackupChainAdmissionState.Broken : BackupChainAdmissionState.Active,
                    BrokenReason = brokenReason,
                    RecoveryModel = recoveryModel
                });

                backups.Add(new RetentionBackup(
                    artifactId, dbName, isCopyOnly && type == BackupTypes.Full ? null : familyId, type, finishedAt, proven,
                    Successful: rng.Next(25) != 0,
                    Copies: copies,
                    ForkId: fork,
                    FirstLsn: firstLsn,
                    LastLsn: lastLsn,
                    DifferentialBaseLsn: diffBase));

                if (sec > maxSec) maxSec = sec;
            }
        }

        var now = rng.Next(10) == 0 ? T0.AddSeconds(Math.Max(1, maxSec - rng.Next(1, 200))) : T0.AddSeconds(maxSec + 60);
        DateTimeOffset[] cutoffs = [T0.AddSeconds(maxSec / 3), T0.AddSeconds((maxSec * 2) / 3), T0.AddSeconds(maxSec)];
        return new Scenario(seed, currentDb, now, members, backups, lost, cutoffs);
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
