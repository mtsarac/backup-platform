using BackupPlatform.Application.Backups;
using BackupPlatform.BackupProviders.MSSQL.Backup;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Infrastructure.Restores;
using Microsoft.Extensions.Logging.Abstractions;
using WireChain = BackupPlatform.Contracts.Backups.BackupChainMetadata;

namespace BackupPlatform.IntegrationTests.MsSql;

[Collection(MsSqlCollection.Name)]
public sealed class RetentionRealRestoreIntegrationTests(MsSqlFixture sql)
{
    private static readonly TimeSpan SecondBoundary = TimeSpan.FromMilliseconds(1100);

    private sealed record Taken(string Staged, WireChain Chain);

    private sealed class History(MsSqlFixture sql, string source, RetentionServiceWorld world, BackupStoreHarness harness, StoreAgent agent, BackupJob job)
    {
        private readonly RunStoreFacade _store = harness.Store();

        public Dictionary<string, string> Keys { get; } = new();

        public int Rows { get; private set; }

        public async Task<IReadOnlyList<RestoreChainMember>> Members(DateTimeOffset now) =>
            await new PostgreSqlRestorePointStore(world.DbOptions(), new MutableTenantContext(agent.TenantId))
                .ListMembersAsync(agent.TenantId, job.Id, now, default);

        public string KeyOf(Guid artifactId)
        {
            using var context = harness.Database.CreatePlatformContext();
            return context.BackupReplicas.Single(replica => replica.ArtifactId == artifactId).Key;
        }

        public Guid ArtifactOf(string name)
        {
            using var context = harness.Database.CreatePlatformContext();
            return context.BackupReplicas.Single(replica => replica.Key == Keys[name]).ArtifactId;
        }

        public Task InsertWithoutWaiting() => sql.ExecuteAsync($"INSERT [{source}].dbo.Rows VALUES ({++Rows})");

        public async Task Insert()
        {
            await InsertWithoutWaiting();
            await Task.Delay(SecondBoundary);
        }

        public async Task<DateTimeOffset> ServerNow() =>
            (DateTimeOffset)(await sql.QueryAsync("SELECT SYSDATETIMEOFFSET()"))[0][0]!;

        public async Task<Taken> Take(string name, string backupType)
        {
            var staged = sql.StagedFileName(name);
            var path = SqlServerBackupCommandBuilder.QuoteStringLiteral(sql.Staging.ServerDirectory.Value + "/" + staged);
            await sql.ExecuteAsync(backupType == BackupTypes.TransactionLog
                ? $"BACKUP LOG [{source}] TO DISK = {path} WITH CHECKSUM"
                : $"BACKUP DATABASE [{source}] TO DISK = {path} WITH CHECKSUM" + (backupType == BackupTypes.Differential ? ", DIFFERENTIAL" : ""));
            var set = (await sql.QueryAsync($"""
                SELECT TOP (1) s.first_lsn, s.last_lsn, s.database_backup_lsn, s.differential_base_lsn, s.family_guid, s.last_recovery_fork_guid,
                    TODATETIMEOFFSET(s.backup_finish_date, DATEPART(TZOFFSET, SYSDATETIMEOFFSET()))
                FROM msdb.dbo.backupset AS s WHERE s.database_name = N'{source}' ORDER BY s.backup_set_id DESC
                """))[0];
            var finished = (DateTimeOffset)set[6]!;
            return new Taken(staged, new WireChain
            {
                BackupType = backupType, FirstLsn = (decimal)set[0]!, LastLsn = (decimal)set[1]!, AnchorBaseLsn = (decimal?)set[2],
                DifferentialBaseLsn = (decimal?)set[3], DatabaseFamilyId = (Guid)set[4]!, RecoveryForkId = (Guid)set[5]!,
                BackupFinishedAt = finished, LastValidRestoreTime = finished, RecoveryModel = "Full", IsCopyOnly = false, SourceUtcOffsetMinutes = 0, DatabaseName = "Database"
            });
        }

        public async Task Publish(string name, Taken taken)
        {
            Keys[name] = $"{job.Id:N}/{name}.bak";
            var content = await File.ReadAllBytesAsync(Path.Combine(sql.Staging.AgentDirectory.Value, taken.Staged));
            world.Place(Keys[name], content: content);
            var at = taken.Chain.BackupFinishedAt;
            await RetentionRestorePathTests.CompleteLogAsync(_store, agent, job, name, at, taken.Chain,
                [new BackupReplicaResult("central", "local", Keys[name], content.Length, BackupStoreHarness.ArtifactHash, "sha256", "Verified", "ReadBack", at, at)]);
        }

        public async Task<int[]> Restore(IReadOnlyList<RestoreChainMember> members, DateTimeOffset at, DateTimeOffset now, string suffix,
            bool wholeLogs = false)
        {
            var target = RestorePointResolver.Resolve(members, at, now).Target!;
            Assert.True(target.IsCovered, target.Reason);
            var database = $"{source}_{suffix}";
            var files = await sql.QueryAsync($"SELECT name, type_desc FROM [{source}].sys.database_files");
            var moves = string.Join(", ", files.Select(file =>
                $"MOVE N'{file[0]}' TO N'/var/opt/mssql/data/{database}_{file[0]}{((string)file[1]! == "LOG" ? ".ldf" : ".mdf")}'"));
            foreach (var member in target.Members)
            {
                var name = Keys.Single(pair => pair.Value == KeyOf(member.ArtifactId)).Key;
                var staged = sql.StagedFileName(name + suffix);
                var copy = Path.Combine(sql.Staging.AgentDirectory.Value, staged);
                File.Copy(world.PathOf(Keys[name]), copy);
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(copy, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
                var path = SqlServerBackupCommandBuilder.QuoteStringLiteral(sql.Staging.ServerDirectory.Value + "/" + staged);
                var stopAt = at.ToString("yyyy-MM-ddTHH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);
                var statement = member.IsLog
                    ? $"RESTORE LOG [{database}] FROM DISK = {path} WITH NORECOVERY{(wholeLogs ? "" : $", STOPAT = N'{stopAt}'")}"
                    : $"RESTORE DATABASE [{database}] FROM DISK = {path} WITH NORECOVERY, {moves}";
                if (member == target.Members[0]) await sql.ExecuteCreatingAsync(database, statement);
                else await sql.ExecuteOnceAsync(statement);
            }
            await sql.ExecuteOnceAsync($"RESTORE DATABASE [{database}] WITH RECOVERY");
            try
            {
                return [.. (await sql.QueryAsync($"SELECT Value FROM [{database}].dbo.Rows ORDER BY Value")).Select(value => (int)value[0]!)];
            }
            finally
            {
                await sql.ExecuteAsync($"DROP DATABASE [{database}]");
            }
        }
    }

    [Fact]
    public Task After_retention_deleted_the_old_end_sql_server_restores_the_exact_cutoff() => RetentionServiceWorld.RunAsync(async world =>
    {
        var source = $"bp_it_ret_{sql.Suffix}";
        await sql.CreateScratchDatabaseAsync(source);
        await sql.ExecuteAsync($"ALTER DATABASE [{source}] SET RECOVERY FULL");
        await sql.ExecuteAsync($"CREATE TABLE [{source}].dbo.Rows (Value int NOT NULL)");
        world.Resolver.Add(BackupPlatform.StorageProviders.Abstractions.StorageProviderId.Central, "local", null, world.Storage);
        var harness = world.Harness;
        var agent = await harness.AddAgentAsync();
        var job = await RetentionRestorePathTests.AddChainJobAsync(harness, agent,
            RetentionKit.Policy(keepFor: TimeSpan.FromDays(10), grace: TimeSpan.FromHours(1)), differentials: true);
        var history = new History(sql, source, world, harness, agent, job);

        await history.Insert();
        await history.Publish("full-a", await history.Take("full-a", BackupTypes.Full));
        await history.Insert();
        await history.Publish("log-0", await history.Take("log-0", BackupTypes.TransactionLog));
        await history.Insert();
        var fullB = await history.Take("full-b", BackupTypes.Full);
        await history.Insert();
        await history.Publish("full-b", fullB);
        await history.Publish("log-1", await history.Take("log-1", BackupTypes.TransactionLog));
        await history.Insert();
        var beforeDiff = await history.ServerNow();
        var rowsBeforeDiff = history.Rows;
        await Task.Delay(SecondBoundary);
        await history.Insert();
        var lastLog = await history.Take("log-2", BackupTypes.TransactionLog);
        await history.Publish("log-2", lastLog);
        while (await history.ServerNow() < lastLog.Chain.BackupFinishedAt + SecondBoundary) await Task.Delay(TimeSpan.FromMilliseconds(100));
        await history.Publish("diff", await history.Take("diff", BackupTypes.Differential));
        await history.Insert();
        var cutoff = await history.ServerNow();
        var rowsAtCutoff = history.Rows;
        await Task.Delay(SecondBoundary);
        await history.Insert();
        await history.Publish("log-3", await history.Take("log-3", BackupTypes.TransactionLog));

        var now = cutoff + TimeSpan.FromDays(10);
        var clock = new MutableClock(now);
        var retention = new RetentionStoreFacade(world.DbOptions(), null, new StorageObjectProbe(world.Resolver, NullLogger<StorageObjectProbe>.Instance));
        var service = world.Service("node-a", clock, retention);
        await service.RunCycleAsync(default);
        var claims = await retention.ClaimDueDeletionsAsync("node-a", now.AddHours(2), TimeSpan.FromMinutes(5), 100, default);
        foreach (var claim in claims)
        {
            Assert.True(await world.Storage.DeleteAsync(new BackupPlatform.StorageProviders.Abstractions.StorageObjectKey(claim.Key), default));
            Assert.True(await retention.CompleteDeletionAsync(claim.ReplicaId, claim.LeaseToken, now.AddHours(2), default));
        }

        Assert.Equal([history.Keys["full-a"], history.Keys["log-0"]], claims.Select(claim => claim.Key).Order());

        var members = await history.Members(now);

        Assert.Equal(Enumerable.Range(1, rowsAtCutoff), await history.Restore(members, cutoff, now, "cutoff"));
        Assert.Equal(Enumerable.Range(1, rowsBeforeDiff), await history.Restore(members, beforeDiff, now, "between"));

        DateTimeOffset shared = default;
        string[] sameSecond = [];
        for (var attempt = 0; attempt < 30 && sameSecond.Length == 0; attempt++)
        {
            await sql.ExecuteAsync("WHILE DATEPART(millisecond, SYSDATETIME()) > 100 WAITFOR DELAY '00:00:00.010'");
            await history.InsertWithoutWaiting();
            var first = await history.Take($"same-a{attempt}", BackupTypes.TransactionLog);
            await history.InsertWithoutWaiting();
            var second = await history.Take($"same-b{attempt}", BackupTypes.TransactionLog);
            await history.Publish($"same-a{attempt}", first);
            await history.Publish($"same-b{attempt}", second);
            if (first.Chain.BackupFinishedAt != second.Chain.BackupFinishedAt) continue;
            shared = second.Chain.BackupFinishedAt;
            sameSecond = [history.Keys[$"same-a{attempt}"], history.Keys[$"same-b{attempt}"]];
        }
        Assert.NotEmpty(sameSecond);
        members = await history.Members(now);

        Assert.Equal(sameSecond, RestorePointResolver.Resolve(members, shared, now).Target!.Members.TakeLast(2).Select(member => history.KeyOf(member.ArtifactId)));
        Assert.Equal(Enumerable.Range(1, history.Rows), await history.Restore(members, shared, now, "same", wholeLogs: true));
    });

    [Fact]
    public Task A_log_kept_after_the_marking_is_restored_by_sql_server_after_the_deletions() => RetentionServiceWorld.RunAsync(async world =>
    {
        var source = $"bp_it_kept_{sql.Suffix}";
        await sql.CreateScratchDatabaseAsync(source);
        await sql.ExecuteAsync($"ALTER DATABASE [{source}] SET RECOVERY FULL");
        await sql.ExecuteAsync($"CREATE TABLE [{source}].dbo.Rows (Value int NOT NULL)");
        world.Resolver.Add(BackupPlatform.StorageProviders.Abstractions.StorageProviderId.Central, "local", null, world.Storage);
        var harness = world.Harness;
        var agent = await harness.AddAgentAsync();
        var job = await RetentionRestorePathTests.AddChainJobAsync(harness, agent,
            RetentionKit.Policy(keepFor: TimeSpan.FromDays(1), grace: TimeSpan.FromHours(1)), differentials: true);
        var history = new History(sql, source, world, harness, agent, job);

        async Task TakeAndPublish(string name, string backupType)
        {
            await history.Insert();
            await history.Publish(name, await history.Take(name, backupType));
        }

        await TakeAndPublish("old-full", BackupTypes.Full);
        await TakeAndPublish("full", BackupTypes.Full);
        await TakeAndPublish("early-log", BackupTypes.TransactionLog);
        await TakeAndPublish("diff", BackupTypes.Differential);
        await TakeAndPublish("log", BackupTypes.TransactionLog);
        await TakeAndPublish("kept-log", BackupTypes.TransactionLog);
        var rowsAtKept = history.Rows;
        await TakeAndPublish("later-log", BackupTypes.TransactionLog);
        await TakeAndPublish("next-full", BackupTypes.Full);

        var now = await history.ServerNow() + TimeSpan.FromDays(10);
        var due = now.AddHours(2);
        var retention = new RetentionStoreFacade(world.DbOptions(), null, new StorageObjectProbe(world.Resolver, NullLogger<StorageObjectProbe>.Instance));
        await retention.ApplyExpiredRetentionAsync(now, 1000, default);
        var cancelled = await retention.CancelDeleteAsync(agent.TenantId, history.ArtifactOf("kept-log"), now, default, Guid.NewGuid());
        Assert.Equal(BackupArtifactCancelKind.Restored, cancelled.Kind);
        var claims = await retention.ClaimDueDeletionsAsync("node-a", due, TimeSpan.FromMinutes(5), 100, default);
        foreach (var claim in claims)
        {
            Assert.True(await world.Storage.DeleteAsync(new BackupPlatform.StorageProviders.Abstractions.StorageObjectKey(claim.Key), default));
            Assert.True(await retention.CompleteDeletionAsync(claim.ReplicaId, claim.LeaseToken, due, default));
        }

        Assert.Equal(new[] { "early-log", "later-log", "old-full" }.Select(name => history.Keys[name]).Order(), claims.Select(claim => claim.Key).Order());
        var members = await history.Members(due);
        var at = members.Single(member => member.ArtifactId == history.ArtifactOf("kept-log")).BackupFinishedAt;
        Assert.Equal(Enumerable.Range(1, rowsAtKept), await history.Restore(members, at, due, "kept", wholeLogs: true));
    });

    [Fact]
    public async Task Sql_server_restores_a_full_with_the_differential_and_log_of_a_new_recovery_fork()
    {
        var source = $"bp_it_fork_{sql.Suffix}";
        await sql.CreateScratchDatabaseAsync(source);
        await sql.ExecuteAsync($"ALTER DATABASE [{source}] SET RECOVERY FULL");
        await sql.ExecuteAsync($"CREATE TABLE [{source}].dbo.Rows (Value int NOT NULL)");
        var files = new Dictionary<Guid, string>();
        var members = new List<RestoreChainMember>();

        async Task Insert(int value)
        {
            await sql.ExecuteAsync($"INSERT [{source}].dbo.Rows VALUES ({value})");
            await Task.Delay(SecondBoundary);
        }

        async Task Take(string type)
        {
            var path = SqlServerBackupCommandBuilder.QuoteStringLiteral(
                sql.Staging.ServerDirectory.Value + "/" + sql.StagedFileName($"fork-{members.Count}"));
            await sql.ExecuteAsync(type == BackupTypes.TransactionLog
                ? $"BACKUP LOG [{source}] TO DISK = {path} WITH CHECKSUM"
                : $"BACKUP DATABASE [{source}] TO DISK = {path} WITH CHECKSUM" + (type == BackupTypes.Differential ? ", DIFFERENTIAL" : ""));
            var set = (await sql.QueryAsync($"""
                SELECT TOP (1) s.first_lsn, s.last_lsn, s.differential_base_lsn, s.family_guid, s.last_recovery_fork_guid,
                    TODATETIMEOFFSET(s.backup_finish_date, DATEPART(TZOFFSET, SYSDATETIMEOFFSET()))
                FROM msdb.dbo.backupset AS s WHERE s.database_name = N'{source}' ORDER BY s.backup_set_id DESC
                """))[0];
            var id = Guid.NewGuid();
            files[id] = path;
            members.Add(new RestoreChainMember
            {
                ArtifactId = id, ChainId = id, AnchorArtifactId = id, DatabaseName = source, BackupType = type,
                FirstLsn = (decimal)set[0]!, LastLsn = (decimal)set[1]!, DifferentialBaseLsn = (decimal?)set[2],
                DatabaseFamilyId = (Guid)set[3]!, RecoveryForkId = (Guid)set[4]!, BackupFinishedAt = (DateTimeOffset)set[5]!
            });
        }

        async Task<string> ServerNow() => (string)(await sql.QueryAsync("SELECT CONVERT(varchar(23), SYSDATETIME(), 126)"))[0][0]!;

        await Insert(1);
        await Take(BackupTypes.Full);
        await Insert(2);
        var rewindTo = await ServerNow();
        await Task.Delay(SecondBoundary);
        await Insert(3);
        await Take(BackupTypes.TransactionLog);
        await sql.ExecuteAsync($"ALTER DATABASE [{source}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE");
        await sql.ExecuteOnceAsync($"RESTORE DATABASE [{source}] FROM DISK = {files[members[0].ArtifactId]} WITH REPLACE, NORECOVERY");
        await sql.ExecuteOnceAsync($"RESTORE LOG [{source}] FROM DISK = {files[members[1].ArtifactId]} WITH NORECOVERY, STOPAT = N'{rewindTo}'");
        await sql.ExecuteOnceAsync($"RESTORE DATABASE [{source}] WITH RECOVERY");
        await sql.ExecuteAsync($"ALTER DATABASE [{source}] SET MULTI_USER");
        await Insert(10);
        await Take(BackupTypes.Differential);
        await Insert(11);
        await Take(BackupTypes.TransactionLog);
        Assert.NotEqual(members[0].RecoveryForkId, members[2].RecoveryForkId);

        var at = members[3].BackupFinishedAt;
        var target = RestorePointResolver.Resolve(members, at, at.AddMinutes(1)).Target!;
        Assert.Equal([members[0].ArtifactId, members[2].ArtifactId, members[3].ArtifactId], target.Members.Select(member => member.ArtifactId));

        var database = $"{source}_restored";
        var moves = string.Join(", ", (await sql.QueryAsync($"SELECT name, type_desc FROM [{source}].sys.database_files")).Select(file =>
            $"MOVE N'{file[0]}' TO N'/var/opt/mssql/data/{database}_{file[0]}{((string)file[1]! == "LOG" ? ".ldf" : ".mdf")}'"));
        await sql.ExecuteCreatingAsync(database, $"RESTORE DATABASE [{database}] FROM DISK = {files[target.Members[0].ArtifactId]} WITH NORECOVERY, {moves}");
        await sql.ExecuteOnceAsync($"RESTORE DATABASE [{database}] FROM DISK = {files[target.Members[1].ArtifactId]} WITH NORECOVERY");
        await sql.ExecuteOnceAsync($"RESTORE LOG [{database}] FROM DISK = {files[target.Members[2].ArtifactId]} WITH RECOVERY");
        try
        {
            Assert.Equal([1, 2, 10, 11], (await sql.QueryAsync($"SELECT Value FROM [{database}].dbo.Rows ORDER BY Value")).Select(value => (int)value[0]!));
        }
        finally
        {
            await sql.ExecuteAsync($"DROP DATABASE [{database}]");
        }
    }
}
