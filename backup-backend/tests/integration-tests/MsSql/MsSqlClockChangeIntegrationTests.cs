using BackupPlatform.Application.Restores;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL;
using BackupPlatform.Domain.Restores;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Testcontainers.MsSql;

namespace BackupPlatform.IntegrationTests.MsSql;

[CollectionDefinition(MsSqlClockChangeCollection.Name, DisableParallelization = true)]
public sealed class MsSqlClockChangeCollection
{
    public const string Name = "mssql clock change";
}

[Collection(MsSqlClockChangeCollection.Name)]
public sealed class MsSqlClockChangeIntegrationTests
{
    private const string Staging = "/var/opt/mssql/staging";
    private const string Later = "Europe/Istanbul";
    private const string Earlier = "Europe/Berlin";

    [Theory]
    [InlineData(Later, Earlier)]
    [InlineData(Earlier, Later)]
    public async Task ARestoreAcrossAChangeOfTheClockNeverGivesLessThanTheChosenTime(string zoneBefore, string zoneAfter)
    {
        var directory = TestContainers.CreateMsSqlStagingDirectory();
        var builder = TestContainers.MsSqlWithStaging(directory, Staging, TestContainers.ZonedNetwork, user: "root").WithEnvironment("MSSQL_MEMORY_LIMIT_MB", "2048");
        await using var container = builder.Build();
        await container.StartAsync();
        await ChangeClockAsync(container, zoneBefore);

        await ExecuteAsync(container, "CREATE DATABASE clock;");
        await ExecuteAsync(container, "ALTER DATABASE clock SET RECOVERY FULL; CREATE TABLE clock.dbo.ledger (id int PRIMARY KEY);");
        var full = await BackUpAsync(container, directory, "full.bak", DatabaseBackupType.Full);
        var first = await CommitAsync(container, 1);
        await CommitAsync(container, 2);
        await ChangeClockAsync(container, zoneAfter);
        await CommitAsync(container, 3);
        var third = await NowAsync(container);
        await CommitAsync(container, 4);
        await ExecuteAsync(container, """
            CREATE EVENT SESSION bp_order ON SERVER ADD EVENT sqlserver.sql_batch_completed ADD TARGET package0.ring_buffer
                WITH (MAX_DISPATCH_LATENCY = 1 SECONDS);
            """);
        await ExecuteAsync(container, "ALTER EVENT SESSION bp_order ON SERVER STATE = START;");
        var log = await BackUpAsync(container, directory, "log.trn", DatabaseBackupType.TransactionLog);
        await AssertTheClockIsReadBeforeTheVerificationAsync(container);

        Assert.NotEqual(full.SourceUtcOffsetMinutes, log.SourceUtcOffsetMinutes);
        Assert.InRange(log.BackupFinishedAt, third, await NowAsync(container));
        RestorePartReplica[] parts =
        [
            new(1, null!, RestoreSourceAccess.CentralStorage, "", "", null, full.SourceUtcOffsetMinutes),
            new(2, null!, RestoreSourceAccess.CentralStorage, "", "", log.BackupFinishedAt, log.SourceUtcOffsetMinutes)
        ];
        var early = RestoreService.StopTime(first, parts);
        var late = RestoreService.StopTime(third, parts);
        var beforeChange = await RestoreAsync(container, "before_change", early.StopAt, early.EndOfLogAfterClockChange, early.ClockChangeMinutes);
        var afterChange = await RestoreAsync(container, "after_change", late.StopAt, late.EndOfLogAfterClockChange, late.ClockChangeMinutes);

        if (zoneBefore == Later)
        {
            Assert.Equal("1", Rows(beforeChange));
            var warning = Assert.Single(afterChange.Result.Warnings, warning => warning.Code is "restored-to-end-of-log" or "clock-changed-near-chosen-time");
            Assert.Equal("restored-to-end-of-log", warning.Code);
            var withoutRecovery = await RestoreAsync(container, "no_recovery", late.StopAt, endOfLog: null);
            Assert.Equal(DatabaseRestoreStatus.Failed, withoutRecovery.Result.Status);
            Assert.Equal("RESTORING", withoutRecovery.Result.DatabaseState);
        }
        else
        {
            Assert.StartsWith("1", Rows(beforeChange), StringComparison.Ordinal);
            var warning = Assert.Single(afterChange.Result.Warnings, warning => warning.Code is "restored-to-end-of-log" or "clock-changed-near-chosen-time");
            Assert.Equal("clock-changed-near-chosen-time", warning.Code);
            Assert.Contains($"up to {Math.Abs(log.SourceUtcOffsetMinutes!.Value - full.SourceUtcOffsetMinutes!.Value)} minutes", warning.Message, StringComparison.Ordinal);
        }

        Assert.StartsWith("1,2,3", Rows(afterChange), StringComparison.Ordinal);
    }

    private static string Rows((DatabaseRestoreResult Result, string? Rows) restore)
    {
        Assert.True(restore.Result.Status == DatabaseRestoreStatus.Succeeded, $"{restore.Result.Failure?.ReasonCode}: {restore.Result.Failure?.Message}");
        return restore.Rows!;
    }

    private static async Task AssertTheClockIsReadBeforeTheVerificationAsync(MsSqlContainer container)
    {
        await Task.Delay(TimeSpan.FromSeconds(3));
        var batches = (string)(await ExecuteAsync(container, """
            SELECT STRING_AGG(CAST(node.value('(data[@name="batch_text"]/value)[1]', 'nvarchar(max)') AS nvarchar(max)), N'|')
            FROM (SELECT CAST(t.target_data AS xml) AS data FROM sys.dm_xe_session_targets t
                JOIN sys.dm_xe_sessions s ON s.address = t.event_session_address WHERE s.name = N'bp_order') buffer
            CROSS APPLY buffer.data.nodes('//event') events(node);
            """))!;
        var backup = batches.IndexOf("BACKUP LOG", StringComparison.Ordinal);
        var verification = batches.IndexOf("RESTORE VERIFYONLY", backup, StringComparison.Ordinal);
        Assert.True(backup >= 0 && verification > backup, batches);
        Assert.Contains("SYSUTCDATETIME", batches[backup..verification], StringComparison.Ordinal);
    }

    private static async Task ChangeClockAsync(MsSqlContainer container, string zone)
    {
        var linked = await container.ExecAsync(["ln", "-sfn", "/usr/share/zoneinfo/" + zone, "/etc/localtime"]);
        if (linked.ExitCode != 0) throw new InvalidOperationException(linked.Stderr);
        await container.StopAsync();
        await container.StartAsync();
        await WaitForEveryDatabaseAsync(container);
    }

    private static async Task WaitForEveryDatabaseAsync(MsSqlContainer container)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        while (true)
        {
            try
            {
                await ExecuteAsync(container, "IF DB_ID('clock') IS NOT NULL EXEC('SELECT TOP 0 * FROM clock.sys.objects');");
                await ExecuteAsync(container, "SELECT TOP 0 * FROM msdb.dbo.backupset;");
                if (await ExecuteAsync(container, "SELECT COUNT(*) FROM sys.databases WHERE state <> 0;") is 0) return;
            }
            catch (SqlException) when (!timeout.IsCancellationRequested)
            {
            }

            await Task.Delay(TimeSpan.FromSeconds(1), timeout.Token);
        }
    }

    private static async Task<SqlConnection> OpenAsync(MsSqlContainer container)
    {
        var connection = new SqlConnection(new SqlConnectionStringBuilder(container.GetConnectionString()) { Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<object?> ExecuteAsync(MsSqlContainer container, string sql)
    {
        await using var connection = await OpenAsync(container);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 120 };
        return await command.ExecuteScalarAsync();
    }

    private static async Task<DateTimeOffset> NowAsync(MsSqlContainer container) => new(DateTime.SpecifyKind((DateTime)(await ExecuteAsync(container, """
        DECLARE @from datetime2(7) = SYSUTCDATETIME();
        WHILE DATEDIFF(second, @from, SYSUTCDATETIME()) < 2 WAITFOR DELAY '00:00:00.020';
        SELECT DATETRUNC(second, SYSUTCDATETIME());
        """))!, DateTimeKind.Utc));

    private static async Task<DateTimeOffset> CommitAsync(MsSqlContainer container, int id)
    {
        await NowAsync(container);
        await ExecuteAsync(container, $"INSERT clock.dbo.ledger VALUES ({id});");
        return await NowAsync(container);
    }

    private static DatabaseConnectionSettings Settings(MsSqlContainer container) =>
        new(new DatabaseEndpoint(container.Hostname, container.GetMappedPublicPort(1433), null), new DatabaseConnectionOptions(trustServerCertificate: true));

    private static PasswordDatabaseCredential Credential() => new(MsSqlBuilder.DefaultUsername, new DatabaseSecret(MsSqlBuilder.DefaultPassword));

    private static async Task<DatabaseBackupChainMetadata> BackUpAsync(MsSqlContainer container, string directory, string file, DatabaseBackupType type)
    {
        var logger = new FailureLog();
        var result = await new SqlServerBackupProvider(logger).ExecuteFullBackupAsync(
            Settings(container), Credential(),
            new FullBackupRequest("clock", StagingArea.Mapped(new DatabaseServerPath(Staging), new AgentPath(directory)), file, type: type),
            progress: null, CancellationToken.None);
        Assert.True(result.Status == FullBackupStatus.Succeeded, $"{type} {result.Failure?.ReasonCode}: {result.Failure?.Message} {string.Join(Environment.NewLine, logger.Failures)}");
        return result.ChainMetadata!;
    }

    private static async Task<(DatabaseRestoreResult Result, string? Rows)> RestoreAsync(MsSqlContainer container, string target,
        DateTimeOffset? stopAt, DateTimeOffset? endOfLog, int? clockChangeMinutes = null)
    {
        var provider = new SqlServerRestoreProvider(NullLogger<SqlServerRestoreProvider>.Instance);
        var steps = new List<DatabaseRestoreStep>();
        foreach (var file in new[] { "full.bak", "log.trn" })
        {
            var path = new DatabaseServerPath($"{Staging}/{file}");
            var inspected = await provider.InspectBackupAsync(Settings(container), Credential(), new RestoreInspectionRequest(path, false), CancellationToken.None);
            steps.Add(new DatabaseRestoreStep(path, inspected.Inspection!));
        }

        var planned = await provider.PlanRestoreAsync(Settings(container), Credential(),
            new RestorePlanRequest(target, DatabaseRestoreMode.NewDatabase, false, steps[0].Inspection), CancellationToken.None);
        var result = await provider.ExecuteRestoreAsync(Settings(container), Credential(),
            new DatabaseRestoreRequest(target, steps, DatabaseRestoreMode.NewDatabase, false, planned.Plan!) { StopAt = stopAt, EndOfLogAfterClockChange = endOfLog, ClockChangeMinutes = clockChangeMinutes },
            progress: null, CancellationToken.None);
        var rows = result.Status == DatabaseRestoreStatus.Succeeded
            ? (string?)await ExecuteAsync(container, $"SELECT STRING_AGG(id, ',') WITHIN GROUP (ORDER BY id) FROM [{target}].dbo.ledger;")
            : null;
        return (result, rows);
    }

    private sealed class FailureLog : ILogger<SqlServerBackupProvider>
    {
        public List<string> Failures { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel)) Failures.Add($"{formatter(state, exception)} {exception?.Message}");
        }
    }
}
