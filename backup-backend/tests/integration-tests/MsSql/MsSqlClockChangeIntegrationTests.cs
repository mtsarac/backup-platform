using System.Globalization;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Testcontainers.MsSql;

namespace BackupPlatform.IntegrationTests.MsSql;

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
        var directory = Directory.CreateTempSubdirectory("bp_it_clock_").FullName;
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(directory, UnixFileMode.SetGroup | UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);
        var builder = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2025-latest").WithBindMount(directory, Staging);
        if (OperatingSystem.IsLinux())
            builder = builder.WithCreateParameterModifier(parameters => (parameters.HostConfig ??= new()).GroupAdd = [getgid().ToString(CultureInfo.InvariantCulture)]);
        await using var container = builder.Build();
        await container.StartAsync();
        await ChangeClockAsync(container, zoneBefore);

        await ExecuteAsync(container, "CREATE DATABASE clock; ALTER DATABASE clock SET RECOVERY FULL; CREATE TABLE clock.dbo.ledger (id int PRIMARY KEY);");
        var full = await BackUpAsync(container, directory, "full.bak", DatabaseBackupType.Full);
        var first = await CommitAsync(container, 1);
        await CommitAsync(container, 2);
        await ChangeClockAsync(container, zoneAfter);
        await CommitAsync(container, 3);
        var third = await NowAsync(container);
        await CommitAsync(container, 4);
        var log = await BackUpAsync(container, directory, "log.trn", DatabaseBackupType.TransactionLog);

        Assert.NotEqual(full.SourceUtcOffsetMinutes, log.SourceUtcOffsetMinutes);
        Assert.InRange(log.BackupFinishedAt, third, await NowAsync(container));
        var offset = TimeSpan.FromMinutes(Math.Max(full.SourceUtcOffsetMinutes!.Value, log.SourceUtcOffsetMinutes!.Value));
        var beforeChange = await RestoreAsync(container, "before_change", first.ToOffset(offset));
        var afterChange = await RestoreAsync(container, "after_change", third.ToOffset(offset));

        if (zoneBefore == Later) Assert.Equal("1", beforeChange);
        else Assert.StartsWith("1", beforeChange, StringComparison.Ordinal);
        Assert.StartsWith("1,2,3", afterChange, StringComparison.Ordinal);
    }

    [System.Runtime.InteropServices.DllImport("libc")]
    private static extern uint getgid();

    private static async Task ChangeClockAsync(MsSqlContainer container, string zone)
    {
        var linked = await container.ExecAsync(["ln", "-sfn", "/usr/share/zoneinfo/" + zone, "/etc/localtime"]);
        if (linked.ExitCode != 0) throw new InvalidOperationException(linked.Stderr);
        await container.StopAsync();
        await container.StartAsync();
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
        var result = await new SqlServerBackupProvider(NullLogger<SqlServerBackupProvider>.Instance).ExecuteFullBackupAsync(
            Settings(container), Credential(),
            new FullBackupRequest("clock", StagingArea.Mapped(new DatabaseServerPath(Staging), new AgentPath(directory)), file, type: type),
            progress: null, CancellationToken.None);
        Assert.True(result.Status == FullBackupStatus.Succeeded, $"{result.Failure?.ReasonCode}: {result.Failure?.Message}");
        return result.ChainMetadata!;
    }

    private static async Task<string> RestoreAsync(MsSqlContainer container, string target, DateTimeOffset stopAt)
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
            new DatabaseRestoreRequest(target, steps, DatabaseRestoreMode.NewDatabase, false, planned.Plan!) { StopAt = stopAt },
            progress: null, CancellationToken.None);
        Assert.True(result.Status == DatabaseRestoreStatus.Succeeded, $"{target}: {result.Failure?.ReasonCode}: {result.Failure?.Message}");
        return (string)(await ExecuteAsync(container, $"SELECT STRING_AGG(id, ',') WITHIN GROUP (ORDER BY id) FROM [{target}].dbo.ledger;"))!;
    }
}
