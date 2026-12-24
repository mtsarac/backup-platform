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

    [Fact]
    public Task After_retention_deleted_the_old_end_sql_server_restores_the_exact_cutoff() => RetentionServiceWorld.RunAsync(async world =>
    {
        var source = $"bp_it_ret_{sql.Suffix}";
        await sql.CreateScratchDatabaseAsync(source);
        await sql.ExecuteAsync($"ALTER DATABASE [{source}] SET RECOVERY FULL");
        await sql.ExecuteAsync($"CREATE TABLE [{source}].dbo.Rows (Value int NOT NULL)");
        world.Resolver.Add(BackupPlatform.StorageProviders.Abstractions.StorageProviderId.Central, "local", null, world.Storage);
        var harness = world.Harness;
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await RetentionRestorePathTests.AddChainJobAsync(harness, agent,
            RetentionKit.Policy(keepFor: TimeSpan.FromDays(10), grace: TimeSpan.FromHours(1)), differentials: true);
        var keys = new Dictionary<string, string>();
        var row = 0;

        async Task Insert()
        {
            await sql.ExecuteAsync($"INSERT [{source}].dbo.Rows VALUES ({++row})");
            await Task.Delay(SecondBoundary);
        }

        async Task<DateTimeOffset> ServerNow() =>
            (DateTimeOffset)(await sql.QueryAsync("SELECT SYSDATETIMEOFFSET()"))[0][0]!;

        async Task<Taken> Take(string name, string backupType)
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

        async Task Publish(string name, Taken taken)
        {
            keys[name] = $"{job.Id:N}/{name}.bak";
            var content = await File.ReadAllBytesAsync(Path.Combine(sql.Staging.AgentDirectory.Value, taken.Staged));
            world.Place(keys[name], content: content);
            var at = taken.Chain.BackupFinishedAt;
            await RetentionRestorePathTests.CompleteLogAsync(store, agent, job, name, at, taken.Chain,
                [new BackupReplicaResult("central", "local", keys[name], content.Length, BackupStoreHarness.ArtifactHash, "sha256", "Verified", "ReadBack", at, at)]);
        }

        await Insert();
        await Publish("full-a", await Take("full-a", BackupTypes.Full));
        await Insert();
        await Publish("log-0", await Take("log-0", BackupTypes.TransactionLog));
        await Insert();
        var fullB = await Take("full-b", BackupTypes.Full);
        await Insert();
        await Publish("full-b", fullB);
        await Publish("log-1", await Take("log-1", BackupTypes.TransactionLog));
        await Insert();
        var beforeDiff = await ServerNow();
        var rowsBeforeDiff = row;
        await Task.Delay(SecondBoundary);
        await Insert();
        var lastLog = await Take("log-2", BackupTypes.TransactionLog);
        await Publish("log-2", lastLog);
        while (await ServerNow() < lastLog.Chain.BackupFinishedAt + SecondBoundary) await Task.Delay(TimeSpan.FromMilliseconds(100));
        await Publish("diff", await Take("diff", BackupTypes.Differential));
        await Insert();
        var cutoff = await ServerNow();
        var rowsAtCutoff = row;
        await Task.Delay(SecondBoundary);
        await Insert();
        await Publish("log-3", await Take("log-3", BackupTypes.TransactionLog));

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

        Assert.Equal([keys["full-a"], keys["log-0"]], claims.Select(claim => claim.Key).Order());

        var members = await new PostgreSqlRestorePointStore(world.DbOptions(), new MutableTenantContext(agent.TenantId))
            .ListMembersAsync(agent.TenantId, job.Id, now, default);

        async Task<int[]> Restore(DateTimeOffset at, string suffix, bool wholeLogs = false)
        {
            var target = RestorePointResolver.Resolve(members, at, now).Target!;
            Assert.True(target.IsCovered, target.Reason);
            var database = $"{source}_{suffix}";
            var files = await sql.QueryAsync($"SELECT name, type_desc FROM [{source}].sys.database_files");
            var moves = string.Join(", ", files.Select(file =>
                $"MOVE N'{file[0]}' TO N'/var/opt/mssql/data/{database}_{file[0]}{((string)file[1]! == "LOG" ? ".ldf" : ".mdf")}'"));
            foreach (var member in target.Members)
            {
                var name = keys.Single(pair => pair.Value == KeyOf(member.ArtifactId)).Key;
                var staged = sql.StagedFileName(name + suffix);
                var copy = Path.Combine(sql.Staging.AgentDirectory.Value, staged);
                File.Copy(world.PathOf(keys[name]), copy);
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

        await using var context = harness.Database.CreatePlatformContext();
        Dictionary<Guid, string> keyByArtifact = [];
        void ReadKeys() => keyByArtifact = context.BackupReplicas.ToDictionary(replica => replica.ArtifactId, replica => replica.Key);
        ReadKeys();
        string KeyOf(Guid artifactId) => keyByArtifact[artifactId];

        Assert.Equal(Enumerable.Range(1, rowsAtCutoff), await Restore(cutoff, "cutoff"));
        Assert.Equal(Enumerable.Range(1, rowsBeforeDiff), await Restore(beforeDiff, "between"));

        DateTimeOffset shared = default;
        string[] sameSecond = [];
        for (var attempt = 0; attempt < 30 && sameSecond.Length == 0; attempt++)
        {
            await sql.ExecuteAsync("WHILE DATEPART(millisecond, SYSDATETIME()) > 100 WAITFOR DELAY '00:00:00.010'");
            await sql.ExecuteAsync($"INSERT [{source}].dbo.Rows VALUES ({++row})");
            var first = await Take($"same-a{attempt}", BackupTypes.TransactionLog);
            await sql.ExecuteAsync($"INSERT [{source}].dbo.Rows VALUES ({++row})");
            var second = await Take($"same-b{attempt}", BackupTypes.TransactionLog);
            await Publish($"same-a{attempt}", first);
            await Publish($"same-b{attempt}", second);
            if (first.Chain.BackupFinishedAt != second.Chain.BackupFinishedAt) continue;
            shared = second.Chain.BackupFinishedAt;
            sameSecond = [keys[$"same-a{attempt}"], keys[$"same-b{attempt}"]];
        }
        Assert.NotEmpty(sameSecond);
        members = await new PostgreSqlRestorePointStore(world.DbOptions(), new MutableTenantContext(agent.TenantId))
            .ListMembersAsync(agent.TenantId, job.Id, now, default);
        ReadKeys();

        Assert.Equal(sameSecond, RestorePointResolver.Resolve(members, shared, now).Target!.Members.TakeLast(2).Select(member => KeyOf(member.ArtifactId)));
        Assert.Equal(Enumerable.Range(1, row), await Restore(shared, "same", wholeLogs: true));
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
