using System.Globalization;
using System.Net;
using System.Text.Json;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Central;
using BackupPlatform.StorageProviders.Ftp;
using BackupPlatform.StorageProviders.Smb;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using BackupPlatform.BackupProviders.MSSQL.Backup;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.IntegrationTests.Backup;
using Microsoft.EntityFrameworkCore;
using Xunit.Abstractions;

namespace BackupPlatform.IntegrationTests.RestoreSmoke;

public sealed class MsSqlChainAcceptanceTests(PostgreSqlFixture database, ITestOutputHelper output) : IClassFixture<PostgreSqlFixture>
{
    [Theory]
    [InlineData("local", "Off", "Europe/Istanbul", "UTC")]
    [InlineData("central", "Required", "UTC", "Europe/Istanbul")]
    [InlineData("sftp", "Required", "Europe/Istanbul", "UTC")]
    [InlineData("smb", "Required", "Europe/Istanbul", "UTC")]
    [InlineData("ftp", "Required", "Europe/Istanbul", "UTC")]
    [InlineData("ftps", "Required", "Europe/Istanbul", "UTC")]
    public async Task AChainTakenByTheRealAgentRestoresExactlyTheRowsCommittedByTheChosenTime(string storage, string encryption, string sourceZone, string targetZone)
    {
        var server = TestContainers.AgentHostMsSqlServerInZone(sourceZone);
        var targetServer = TestContainers.AgentHostMsSqlServerInZone(targetZone);
        var suffix = Guid.NewGuid().ToString("N");
        var source = "bp_chain_src_" + suffix;
        var targets = new List<string>();
        var centralRoot = Directory.CreateTempSubdirectory("bp_chain_central_").FullName;
        await using var sql = new RestoreSmokeSql(server);
        await using var targetSql = new RestoreSmokeSql(targetServer);
        FtpServer? ftp = null;
        try
        {
            if (storage is "ftp" or "ftps")
                ftp = TestContainers.StartFtp(storage == "ftps", storage == "ftps" ? TestContainers.CreateFtpCertificate() : null);
            await sql.CreateDatabaseAsync(source);
            await sql.ExecuteAsync($"ALTER DATABASE [{source}] SET RECOVERY FULL; CREATE TABLE [{source}].dbo.ledger (id int PRIMARY KEY, note nvarchar(40) NOT NULL);");
            var settings = new Dictionary<string, string?>
            {
                ["Backups:Sftp:AllowedPrivateNetworks:0"] = "127.0.0.0/8", ["Backups:Sftp:AllowedPrivateNetworks:1"] = "::1/128",
                ["Backups:Smb:AllowedPrivateNetworks:0"] = $"{TestContainers.SmbServer.Host}/32"
            };
            if (ftp is not null) settings["Backups:Ftp:AllowedPrivateNetworks:0"] = $"{ftp.Host}/32";
            await using var world = await AgentWorld.CreateAsync(database, clock: new MutableClock(live: true), kestrel: true,
                limits: new AgentRateLimitOptions { PollPerAgent = 600 },
                configuration: settings,
                configureServices: services =>
                {
                    if (storage != "central") return;
                    services.RemoveAll<IBackupStorageResolver>();
                    services.AddSingleton<IBackupStorageResolver>(new TenantCentral(centralRoot));
                });
            var tenant = await world.CreateTenantAsync();
            await world.EntitleAsync(tenant.Tenant);
            var agent = await world.DeclareBackupCapabilityAsync(await world.EnrollAsync(tenant));
            await using var host = await AgentHostSmokeProcess.StartAsync(world, agent, output.WriteLine, stagingServer: server);
            await WaitForCapabilityAsync(world, agent, "mssql.backup.log", host);
            var chain = new Chain(tenant, agent, host, sql, server, targetSql, targetServer, source, targets, ftp);

            var destination = storage switch
            {
                "central" => BackupTestDestinations.Central(),
                "sftp" => BackupTestDestinations.Direct("sftp", await AddSftpConnectionAsync(world, tenant.Tenant.Id), primary: true),
                "smb" => BackupTestDestinations.Direct("smb", await AddSmbConnectionAsync(world, tenant.Tenant.Id), primary: true),
                "ftp" or "ftps" => BackupTestDestinations.Direct("ftp", await AddFtpConnectionAsync(world, tenant.Tenant.Id, ftp!), primary: true),
                _ => BackupTestDestinations.Local()
            };
            await chain.CreateJobAsync(destination, encryption);
            await chain.CommitAsync(1, "before full");
            var full = await chain.BackUpAsync(BackupTypes.Full);
            await chain.WaitForNextSecondAsync(await chain.PointAsync(full));
            await chain.CommitAsync(2, "in log 1");
            await chain.BackUpAsync(BackupTypes.TransactionLog);
            await chain.CommitAsync(3, "sentinel kept");
            var middle = await chain.TickAsync();
            await chain.CommitLateAsync(4, "sentinel excluded");
            var secondLog = await chain.BackUpAsync(BackupTypes.TransactionLog);
            await chain.CommitAsync(5, "before differential");
            var differential = await chain.BackUpAsync(BackupTypes.Differential);
            await chain.CommitAsync(6, "terminal kept");
            var terminal = await chain.TickAsync();
            await chain.CommitLateAsync(7, "terminal excluded");
            await chain.BackUpAsync(BackupTypes.TransactionLog);
            await sql.ExecuteAsync($"ALTER DATABASE [{source}] SET RECOVERY BULK_LOGGED;");
            var beforeBulk = await chain.BackUpAsync(BackupTypes.TransactionLog);
            await sql.ExecuteAsync($"SELECT id, note INTO [{source}].dbo.bulk_copy FROM [{source}].dbo.ledger;");
            await chain.CommitAsync(8, "in bulk log");
            var bulkInside = await chain.TickAsync();
            await chain.CommitLateAsync(9, "bulk endpoint");
            await chain.TickAsync();
            var bulk = await chain.BackUpAsync(BackupTypes.TransactionLog);
            var afterBulk = (await chain.TickAsync()).AddSeconds(1);
            await chain.WaitForNextSecondAsync(afterBulk);
            await chain.CommitLateAsync(10, "after the bulk log");
            var last = await chain.BackUpAsync(BackupTypes.TransactionLog);
            await chain.TickAsync();

            string[] log = [BackupTypes.Full, BackupTypes.TransactionLog];
            var earliest = await chain.PointAsync(full);
            var latest = await chain.PointAsync(last);
            var bulkEnd = await chain.PointAsync(bulk);
            var differentialAt = await chain.PointAsync(differential);

            await chain.RestoreAsync("middle", middle, [.. log, BackupTypes.TransactionLog], 3);
            await chain.RestoreAsync("terminal", terminal, [BackupTypes.Full, BackupTypes.Differential, BackupTypes.TransactionLog], 6);
            await chain.RestoreAsync("earliest", earliest, [BackupTypes.Full], 1);
            await chain.RefuseAsync(earliest.AddSeconds(-1), "before-coverage");
            await chain.RestoreAsync("second_log_end", await chain.PointAsync(secondLog), [.. log, BackupTypes.TransactionLog], 4);
            await chain.RestoreAsync("differential", differentialAt, [BackupTypes.Full, BackupTypes.Differential], 5);
            await chain.RestoreAsync("latest", null, [BackupTypes.Full, BackupTypes.Differential, .. Enumerable.Repeat(BackupTypes.TransactionLog, 4)], 10);
            await chain.RestoreAsync("latest_time", latest, [BackupTypes.Full, BackupTypes.Differential, .. Enumerable.Repeat(BackupTypes.TransactionLog, 4)], 10);
            await chain.RefuseAsync(latest.AddSeconds(1), "after-coverage");
            await chain.RestoreAsync("bulk_end", bulkEnd, [BackupTypes.Full, BackupTypes.Differential, .. Enumerable.Repeat(BackupTypes.TransactionLog, 3)], 9);
            Assert.True(bulkEnd.AddSeconds(1) < latest);
            await chain.RestoreAsync("bulk_tail", bulkEnd.AddSeconds(1), [BackupTypes.Full, BackupTypes.Differential, .. Enumerable.Repeat(BackupTypes.TransactionLog, 3)], 9,
                [BackupTypes.Full, BackupTypes.Differential, .. Enumerable.Repeat(BackupTypes.TransactionLog, 4)]);
            Assert.True(afterBulk > bulkEnd && afterBulk < latest);
            await chain.RestoreAsync("after_bulk", afterBulk, [BackupTypes.Full, BackupTypes.Differential, .. Enumerable.Repeat(BackupTypes.TransactionLog, 4)], 9);
            Assert.True(bulkInside > await chain.PointAsync(beforeBulk) && bulkInside < bulkEnd);
            await chain.RefuseAsync(bulkInside, "bulk-logged");

            await chain.BackUpOutsideTheProductAsync();
            await chain.CommitAsync(11, "after the missing log");
            await chain.TickAsync();
            var afterGap = await chain.TickAsync();
            await chain.RunAsync(BackupTypes.TransactionLog);
            await chain.RefuseAsync(afterGap, "after-coverage");

            await chain.RefuseWithoutStoredLogAsync(world, middle, full, secondLog);
            await chain.AssertNoStagedFilesAsync();
        }
        finally
        {
            if (ftp is not null) await ftp.DisposeAsync();
            foreach (var target in targets) await targetSql.DropAsync(target);
            await sql.DropAsync(source);
            Directory.Delete(centralRoot, recursive: true);
        }
    }


    [Fact]
    public async Task AnOlderMomentUsesTheAnchorOfItsOwnChain()
    {
        var server = TestContainers.AgentHostMsSqlServerInZone("UTC");
        var targetServer = TestContainers.AgentHostMsSqlServerInZone("UTC");
        var suffix = Guid.NewGuid().ToString("N");
        var source = "bp_anchor_src_" + suffix;
        var targets = new List<string>();
        await using var sql = new RestoreSmokeSql(server);
        await using var targetSql = new RestoreSmokeSql(targetServer);
        try
        {
            await sql.CreateDatabaseAsync(source);
            await sql.ExecuteAsync($"ALTER DATABASE [{source}] SET RECOVERY FULL; CREATE TABLE [{source}].dbo.ledger (id int PRIMARY KEY, note nvarchar(40) NOT NULL);");
            await using var world = await AgentWorld.CreateAsync(database, clock: new MutableClock(live: true), kestrel: true,
                limits: new AgentRateLimitOptions { PollPerAgent = 600 });
            var tenant = await world.CreateTenantAsync();
            await world.EntitleAsync(tenant.Tenant);
            var agent = await world.DeclareBackupCapabilityAsync(await world.EnrollAsync(tenant));
            await using var host = await AgentHostSmokeProcess.StartAsync(world, agent, output.WriteLine, stagingServer: server);
            await WaitForCapabilityAsync(world, agent, "mssql.backup.log", host);
            var chain = new Chain(tenant, agent, host, sql, server, targetSql, targetServer, source, targets);
            await chain.CreateJobAsync(BackupTestDestinations.Local(), "Off");

            await chain.CommitAsync(1, "before first full");
            var firstFull = await chain.BackUpAsync(BackupTypes.Full);
            await chain.CommitAsync(2, "in first log");
            await chain.BackUpAsync(BackupTypes.TransactionLog);
            var olderMoment = await chain.TickAsync();
            await chain.CommitAsync(3, "before second full");
            await chain.BackUpAsync(BackupTypes.TransactionLog);
            await chain.BackUpAsync(BackupTypes.Full);
            await chain.CommitAsync(4, "in second chain");
            await chain.BackUpAsync(BackupTypes.TransactionLog);
            await chain.TickAsync();

            var listing = await chain.GetAsync($"/backup-jobs/{chain.JobId}/restore-points?at={Uri.EscapeDataString(olderMoment.ToString("O"))}");
            var chainId = listing.GetProperty("target").GetProperty("chainId").GetGuid();
            var path = listing.GetProperty("paths").EnumerateArray().Single(item => item.GetProperty("chainId").GetGuid() == chainId);
            var anchorId = path.GetProperty("anchorArtifactId").GetGuid();
            Assert.Equal(firstFull.GetProperty("id").GetGuid(), anchorId);

            var anchorName = string.Create(CultureInfo.InvariantCulture, $"bp_anchor_{suffix[^24..]}");
            targets.Add(anchorName);
            var anchorPrecheck = await chain.AnchorPrecheckAsync(anchorId, anchorName);
            Assert.True(anchorPrecheck.GetProperty("status").GetString() == "Succeeded", anchorPrecheck.ToString());

            var precheck = await chain.PostAsync($"/backup-jobs/{chain.JobId}/restore-precheck",
                new { at = olderMoment, latest = false, anchorPrecheckId = anchorPrecheck.GetProperty("id").GetGuid() }, HttpStatusCode.OK);
            Assert.Equal("Valid", precheck.GetProperty("outcome").GetString());
            Assert.Equal([BackupTypes.Full, BackupTypes.TransactionLog, BackupTypes.TransactionLog],
                precheck.GetProperty("parts").EnumerateArray().Select(part => part.GetProperty("backupType").GetString()));

            var (restore, target) = await chain.StartRestoreAsync("older_anchor", precheck);
            Assert.True(restore.GetProperty("status").GetString() == "Succeeded", restore.ToString());
            var actual = await targetSql.ScalarAsync(
                $"SELECT STRING_AGG(CONCAT(id, N':', note), N',') WITHIN GROUP (ORDER BY id) FROM {SqlServerBackupCommandBuilder.QuoteIdentifier(target)}.dbo.ledger;") as string;
            Assert.Equal("1:before first full,2:in first log", actual);
        }
        finally
        {
            foreach (var target in targets) await targetSql.DropAsync(target);
            await sql.DropAsync(source);
        }
    }

    private sealed class TenantCentral(string root) : IBackupStorageResolver
    {
        public IStorageProvider? Resolve(TenantId tenantId, string storageProvider, string storageTarget) =>
            storageProvider == StorageProviderTypes.Central ? new CentralStorageProvider(new CentralStorageOptions(root, tenantId.Value.ToString("N"))) : null;
        public IReadOnlyList<BackupManagedStorage> ManagedStorages => [];
    }

    private static async Task WaitForCapabilityAsync(AgentWorld world, EnrolledAgent agent, string capability, AgentHostSmokeProcess host)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        while (true)
        {
            host.AssertAlive();
            await using var context = world.Database.CreatePlatformContext();
            if (await context.AgentCapabilities.AnyAsync(record => record.Identifier == capability
                && record.Support == BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, timeout.Token)) return;
            await Task.Delay(100, timeout.Token);
        }
    }

    private static async Task<Guid> AddSftpConnectionAsync(AgentWorld world, TenantId tenant)
    {
        var server = SftpServer.Current;
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var connection = new StorageConnection(id, tenant, "Chain SFTP", StorageProviderTypes.Sftp, StorageOwnership.TenantManaged, new Dictionary<string, string>
            {
                ["host"] = server.Host, ["port"] = server.Port.ToString(CultureInfo.InvariantCulture), ["username"] = server.User,
                ["authenticationType"] = "password", ["remoteBaseDirectory"] = server.BaseDirectory, ["hostKeyFingerprint"] = server.Fingerprint
            }, true, now);
        connection.AttachSecret($"sc-{id:N}-secret", ["password"], now);
        await using (var db = world.Database.CreatePlatformContext())
        {
            db.StorageConnections.Add(connection);
            await db.SaveChangesAsync();
        }
        await world.Factory.Services.GetRequiredService<ISecretStore>()
            .SetAsync(new SecretReference($"sc-{id:N}-secret"), new SecretValue(JsonSerializer.Serialize(new { password = server.Password })), default);
        return id;
    }

    private static async Task<Guid> AddFtpConnectionAsync(AgentWorld world, TenantId tenant, FtpServer server)
    {
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var configuration = new Dictionary<string, string>
        {
            ["host"] = server.Host, ["port"] = "21", ["username"] = server.User,
            ["encryption"] = server.Fingerprint is null ? "none" : "ftps"
        };
        if (server.Fingerprint is not null) configuration["certificateFingerprint"] = server.Fingerprint;
        var connection = new StorageConnection(id, tenant, "Chain FTP", StorageProviderTypes.Ftp, StorageOwnership.TenantManaged, configuration, true, now);
        connection.AttachSecret($"sc-{id:N}-secret", ["password"], now);
        await using (var db = world.Database.CreatePlatformContext())
        {
            db.StorageConnections.Add(connection);
            await db.SaveChangesAsync();
        }
        await world.Factory.Services.GetRequiredService<ISecretStore>()
            .SetAsync(new SecretReference($"sc-{id:N}-secret"), new SecretValue(JsonSerializer.Serialize(new { password = server.Password })), default);
        return id;
    }

    private static async Task<Guid> AddSmbConnectionAsync(AgentWorld world, TenantId tenant)
    {
        var server = TestContainers.SmbServer;
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var connection = new StorageConnection(id, tenant, "Chain SMB", StorageProviderTypes.Smb, StorageOwnership.TenantManaged, new Dictionary<string, string>
        {
            ["host"] = server.Host, ["share"] = server.Share, ["username"] = server.User
        }, true, now);
        connection.AttachSecret($"sc-{id:N}-secret", ["password"], now);
        await using (var db = world.Database.CreatePlatformContext())
        {
            db.StorageConnections.Add(connection);
            await db.SaveChangesAsync();
        }
        await world.Factory.Services.GetRequiredService<ISecretStore>()
            .SetAsync(new SecretReference($"sc-{id:N}-secret"), new SecretValue(JsonSerializer.Serialize(new { password = server.Password })), default);
        return id;
    }

    private sealed class Chain(TenantSetup tenant, EnrolledAgent agent, AgentHostSmokeProcess host, RestoreSmokeSql sql, MsSqlServer server,
        RestoreSmokeSql targetSql, MsSqlServer targetServer, string source, List<string> targets, FtpServer? ftp = null)
    {
        private readonly string _root = $"/api/tenants/{tenant.Tenant.Id.Value}";
        private Guid _jobId;
        public Guid JobId => _jobId;

        public async Task CreateJobAsync(BackupDestinationContract destination, string encryption)
        {
            var configuration = new BackupExecutionConfiguration
            {
                Host = server.Host, Port = server.Port, Database = source,
                DatabaseLogin = new(server.User, server.Password), TrustServerCertificate = true,
                StagingReference = "default", Destinations = [destination], StoragePrefix = StorageProviderTypes.External(destination.StorageProvider) ? string.Empty : "chain",
                CopyOnly = false, ChecksumPolicy = "Required", CompressionPolicy = "Preferred", EncryptionPolicy = encryption
            };
            var schedule = new { enabled = true, cronExpression = "0 0 1 1 *", timeZone = "UTC" };
            var plan = new { entries = new[] { BackupTypes.Full, BackupTypes.Differential, BackupTypes.TransactionLog }.Select(backupType => new { backupType, schedule }) };
            var job = await PostAsync("/backup-jobs", new { name = "Chain acceptance", agentId = agent.AgentId, configuration, plan }, HttpStatusCode.Created);
            _jobId = job.GetProperty("id").GetGuid();
        }

        public async Task CommitAsync(int id, string note)
        {
            await TickAsync();
            await sql.ExecuteAsync($"INSERT [{source}].dbo.ledger VALUES ({id}, N'{note}');");
        }

        public async Task CommitLateAsync(int id, string note)
        {
            await TickAsync();
            await sql.ExecuteAsync($"""
                WHILE DATEPART(millisecond, SYSUTCDATETIME()) < 900 WAITFOR DELAY '00:00:00.010';
                INSERT [{source}].dbo.ledger VALUES ({id}, N'{note}');
                """);
        }

        public async Task<DateTimeOffset> TickAsync() => new(DateTime.SpecifyKind((DateTime)(await sql.ScalarAsync("""
            DECLARE @from datetime2(7) = SYSUTCDATETIME();
            WHILE DATEDIFF(second, @from, SYSUTCDATETIME()) < 1 WAITFOR DELAY '00:00:00.020';
            SELECT DATETRUNC(second, SYSUTCDATETIME());
            """))!, DateTimeKind.Utc));

        public async Task WaitForNextSecondAsync(DateTimeOffset at)
        {
            var next = new DateTimeOffset((at.ToUniversalTime().UtcTicks / TimeSpan.TicksPerSecond + 1) * TimeSpan.TicksPerSecond, TimeSpan.Zero);
            await sql.ExecuteAsync($"""
                WHILE SYSUTCDATETIME() < CAST('{next:yyyy-MM-ddTHH:mm:ss.fffffff}' AS datetime2) WAITFOR DELAY '00:00:00.020';
                """);
        }

        public async Task BackUpOutsideTheProductAsync()
        {
            var file = $"{source}_outside.trn";
            await sql.ExecuteAsync($"BACKUP LOG [{source}] TO DISK = N'{server.StagingServerDirectory}/{file}';");
            File.Delete(Path.Combine(server.StagingAgentDirectory, file));
        }

        public async Task<JsonElement> RunAsync(string backupType)
        {
            await TickAsync();
            var run = await PostAsync($"/backup-jobs/{_jobId}/runs?backupType={backupType}", null, HttpStatusCode.OK);
            return await WaitAsync("backup-runs", run.GetProperty("id").GetGuid());
        }

        public async Task<JsonElement> BackUpAsync(string backupType)
        {
            var run = await RunAsync(backupType);
            Assert.True(run.GetProperty("status").GetString() == "Succeeded", run.ToString());
            return Assert.Single(Assert.Single(run.GetProperty("attempts").EnumerateArray()).GetProperty("artifacts").EnumerateArray());
        }

        public async Task<DateTimeOffset> PointAsync(JsonElement artifact)
        {
            var listing = await GetAsync($"/backup-jobs/{_jobId}/restore-points");
            var id = artifact.GetProperty("id").GetGuid();
            return listing.GetProperty("paths").EnumerateArray().SelectMany(path => path.GetProperty("members").EnumerateArray())
                .First(member => member.GetProperty("artifactId").GetGuid() == id).GetProperty("at").GetDateTimeOffset();
        }

        public async Task RestoreAsync(string label, DateTimeOffset? at, string[] expectedParts, int expectedRows, string[]? alternateParts = null)
        {
            var precheck = await PrecheckAsync(at);
            Assert.True(precheck.GetProperty("outcome").GetString() == "Valid", $"{label}: {precheck}");
            var parts = precheck.GetProperty("parts").EnumerateArray().Select(part => part.GetProperty("backupType").GetString()!).ToArray();
            Assert.True(parts.SequenceEqual(expectedParts) || (alternateParts is not null && parts.SequenceEqual(alternateParts)), $"{label}: {precheck}");
            var (restore, target) = await StartRestoreAsync(label, precheck);
            Assert.True(restore.GetProperty("status").GetString() == "Succeeded", $"{label}: {restore}");
            Assert.Equal("Online", restore.GetProperty("targetState").GetString());
            if (at is not null) Assert.Equal(at, restore.GetProperty("effectiveTargetTime").GetDateTimeOffset());
            var expected = Rows.Take(expectedRows);
            Assert.Equal(string.Join(',', expected), await RowsAsync(target));
            await targetSql.DropAsync(target);
        }

        public async Task RefuseAsync(DateTimeOffset at, string reason)
        {
            var precheck = await PrecheckAsync(at);
            Assert.Equal(reason, precheck.GetProperty("reason").GetString());
            Assert.Equal(JsonValueKind.Null, precheck.GetProperty("precheckId").ValueKind);
            Assert.Empty(precheck.GetProperty("parts").EnumerateArray());
        }

        public async Task RefuseWithoutStoredLogAsync(AgentWorld world, DateTimeOffset at, JsonElement full, JsonElement log)
        {
            var precheck = await PrecheckAsync(at);
            Assert.True(precheck.GetProperty("outcome").GetString() == "Valid", precheck.ToString());
            var logReplicaId = Assert.Single(log.GetProperty("replicas").EnumerateArray()).GetProperty("id").GetGuid();
            var fullReplicaId = Assert.Single(full.GetProperty("replicas").EnumerateArray()).GetProperty("id").GetGuid();
            await using (var db = world.Database.CreatePlatformContext())
            {
                var replica = await db.BackupReplicas.SingleAsync(entity => entity.Id == logReplicaId);
                if (replica.StorageProvider == StorageProviderTypes.Local)
                    File.Delete(Path.Combine(host.StorageDirectory, replica.Key.Replace('/', Path.DirectorySeparatorChar)));
                else if (replica.StorageProvider == StorageProviderTypes.Smb)
                {
                    var server = TestContainers.SmbServer;
                    var provider = new SmbStorageProvider(new SmbStorageOptions(server.Host, server.Share, null, replica.TenantId.Value, replica.StorageConnectionId),
                        _ => ValueTask.FromResult(new SmbCredential(server.User, server.Password)), new SmbNetworkOptions([$"{server.Host}/32"]));
                    Assert.True(await provider.DeleteAsync(new StorageObjectKey(replica.Key), default));
                }
                else if (replica.StorageProvider == StorageProviderTypes.Ftp)
                {
                    var server = ftp ?? throw new InvalidOperationException("The FTP server was not started.");
                    var options = new FtpStorageOptions(server.Host, 21, server.User, null,
                        server.Fingerprint is null ? FtpEncryptionModes.None : FtpEncryptionModes.Ftps, server.Fingerprint, replica.TenantId.Value, replica.StorageConnectionId);
                    var provider = new FtpStorageProvider(options, _ => ValueTask.FromResult(new FtpCredential(server.Password)),
                        new FtpNetworkOptions([$"{server.Host}/32"]));
                    Assert.True(await provider.DeleteAsync(new StorageObjectKey(replica.Key), default));
                }
                else
                    Assert.True(await world.Factory.Services.GetRequiredService<IBackupStorageResolver>()
                        .Resolve(replica.TenantId, replica.StorageProvider, replica.StorageTarget)!.DeleteAsync(new StorageObjectKey(replica.Key), default));
            }

            var (restore, target) = await StartRestoreAsync("lost_log", precheck);

            Assert.True(restore.GetProperty("status").GetString() == "Failed", restore.ToString());
            Assert.Equal("NotModified", restore.GetProperty("targetState").GetString());
            Assert.Contains(restore.GetProperty("result").GetProperty("preCheck").EnumerateArray(),
                item => item.GetProperty("reasonCode").GetString() == "replica-missing" && item.GetProperty("message").GetString()!.StartsWith("Part 3 (TransactionLog): ", StringComparison.Ordinal));
            Assert.Equal(0, await targetSql.DatabaseCountAsync(target));
            await using var after = world.Database.CreatePlatformContext();
            var status = await after.BackupReplicas.Where(entity => entity.Id == logReplicaId || entity.Id == fullReplicaId)
                .ToDictionaryAsync(entity => entity.Id, entity => entity.VerificationState);
            Assert.Equal("Failed", status[logReplicaId]);
            Assert.Equal("Verified", status[fullReplicaId]);
        }

        public async Task AssertNoStagedFilesAsync()
        {
            var names = string.Join(',', targets.Select(name => $"N'{name}'"));
            const string aggregate = "SELECT STRING_AGG(CAST(device AS nvarchar(max)), N'|') FROM";
            var taken = (string)(await sql.ScalarAsync($"""
                {aggregate} (SELECT DISTINCT m.physical_device_name AS device FROM msdb.dbo.backupset s
                    JOIN msdb.dbo.backupmediafamily m ON m.media_set_id = s.media_set_id WHERE s.database_name = N'{source}') used
                """))!;
            var restored = (string)(await targetSql.ScalarAsync($"""
                {aggregate} (SELECT DISTINCT m.physical_device_name AS device FROM msdb.dbo.restorehistory h
                    JOIN msdb.dbo.backupset s ON s.backup_set_id = h.backup_set_id
                    JOIN msdb.dbo.backupmediafamily m ON m.media_set_id = s.media_set_id WHERE h.destination_database_name IN ({names})) used
                """))!;
            var devices = taken + "|" + restored;
            var staged = devices.Split('|').Where(device => device.StartsWith(server.StagingServerDirectory, StringComparison.Ordinal)).ToArray();
            Assert.NotEmpty(staged);
            Assert.All(staged, device => Assert.False(File.Exists(Path.Combine(server.StagingAgentDirectory, Path.GetFileName(device))), device));
        }

        private static readonly string[] Rows =
        [
            "1:before full", "2:in log 1", "3:sentinel kept", "4:sentinel excluded", "5:before differential",
            "6:terminal kept", "7:terminal excluded", "8:in bulk log", "9:bulk endpoint", "10:after the bulk log"
        ];

        private async Task<string?> RowsAsync(string target) => await targetSql.ScalarAsync(
            $"SELECT STRING_AGG(CONCAT(id, N':', note), N',') WITHIN GROUP (ORDER BY id) FROM {SqlServerBackupCommandBuilder.QuoteIdentifier(target)}.dbo.ledger;") as string;

        private Task<JsonElement> PrecheckAsync(DateTimeOffset? at) =>
            PostAsync($"/backup-jobs/{_jobId}/restore-precheck", new { at, latest = at is null }, HttpStatusCode.OK);
        public async Task<JsonElement> AnchorPrecheckAsync(Guid anchorArtifactId, string databaseName)
        {
            var created = await PostAsync($"/backup-artifacts/{anchorArtifactId}/restore-precheck", new
            {
                agentId = agent.AgentId,
                target = new
                {
                    host = targetServer.Host, port = targetServer.Port, trustServerCertificate = true,
                    databaseCredentialReference = await MsSqlManualAgentSmokeTests.StoreSqlLoginAsync(tenant, agent.AgentId, targetServer.User, targetServer.Password)
                },
                databaseName, mode = "NewDatabase",
                options = new { terminateActiveConnections = false, verifyChecksum = true, verifyBackup = true }
            }, HttpStatusCode.Accepted);
            return await WaitAsync("restores", created.GetProperty("id").GetGuid());
        }

        public async Task<(JsonElement Restore, string Target)> StartRestoreAsync(string label, JsonElement precheck)
        {
            var target = string.Create(CultureInfo.InvariantCulture, $"bp_chain_{label}_{source[^32..]}");
            targets.Add(target);
            var restore = await PostAsync($"/backup-jobs/{_jobId}/restores", new
            {
                precheckId = precheck.GetProperty("precheckId").GetGuid(),
                agentId = agent.AgentId,
                target = new
                {
                    host = targetServer.Host, port = targetServer.Port, trustServerCertificate = true,
                    databaseCredentialReference = await MsSqlManualAgentSmokeTests.StoreSqlLoginAsync(tenant, agent.AgentId, targetServer.User, targetServer.Password)
                },
                databaseName = target
            }, HttpStatusCode.Accepted);
            return (await WaitAsync("restores", restore.GetProperty("id").GetGuid()), target);
        }

        public async Task<JsonElement> PostAsync(string path, object? body, HttpStatusCode expected)
        {
            using var response = await tenant.Admin.SendAsync(HttpMethod.Post, _root + path, body,
                headers: [new("Idempotency-Key", Guid.NewGuid().ToString("N"))]);
            var json = AgentWorld.ReadJson(response);
            Assert.True(response.StatusCode == expected, $"{path}: {response.StatusCode}: {json}");
            return json;
        }

        public async Task<JsonElement> GetAsync(string path)
        {
            using var response = await tenant.Admin.GetAsync(_root + path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return AgentWorld.ReadJson(response);
        }

        private async Task<JsonElement> WaitAsync(string collection, Guid id)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
            while (true)
            {
                host.AssertAlive();
                var detail = await GetAsync($"/{collection}/{id}");
                if (detail.GetProperty("status").GetString() is "Succeeded" or "Failed" or "Cancelled" or "AgentLost") return detail;
                Assert.False(timeout.IsCancellationRequested, $"{collection} did not finish: {detail}");
                await Task.Delay(50);
            }
        }
    }
}
