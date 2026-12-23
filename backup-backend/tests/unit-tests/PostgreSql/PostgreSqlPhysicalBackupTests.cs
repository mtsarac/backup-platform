using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.PostgreSql;
using BackupPlatform.BackupProviders.PostgreSql.Backup;
using BackupPlatform.BackupProviders.PostgreSql.Tools;
using BackupPlatform.UnitTests.Backup;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BackupPlatform.UnitTests.PostgreSql;

public sealed class PostgreSqlPhysicalBackupTests
{
    [Theory]
    [InlineData(PostgreSqlBackupMode.Physical)]
    [InlineData(PostgreSqlBackupMode.Streaming)]
    public async Task PhysicalPreflightFailsClosedWhenBasebackupAndVerificationToolsAreAbsent(PostgreSqlBackupMode mode)
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var provider = new PostgreSqlBackupProvider(NullLogger<PostgreSqlBackupProvider>.Instance, new PostgreSqlProviderOptions(directory, mode));
            var result = await provider.PreCheckFullBackupAsync(
                new DatabaseConnectionSettings(new DatabaseEndpoint("127.0.0.1", port: 1)),
                new PasswordDatabaseCredential("replicator", new DatabaseSecret("not-logged")), new FullBackupPreCheckRequest("orders", [], StagingArea.SameHost(directory)), default);
            Assert.False(result.CanProceed);
            Assert.Contains(result.Items, item => item.ReasonCode == "postgres.physical.tools_missing");
            Assert.DoesNotContain("not-logged", string.Join(" ", result.Items.Select(item => item.Message)));
        }
        finally { Directory.Delete(directory); }
    }

    [Fact]
    public void PhysicalClientFailureKeepsTheToolErrorOutOfTheMessageAndInTheLog()
    {
        var logger = new RecordingLogger<PostgreSqlBackupProvider>();
        var result = new PostgreSqlProcessResult(1, ["pg_basebackup: error: could not connect to server: Connection refused"], false, false, 0);

        var failure = PostgreSqlPhysicalBackupExecutor.ClientFailure(logger, BackupFailureKind.SqlBackupFailed, BackupExecutionStage.BackingUp, "postgres.physical.backup_failed", result);

        Assert.DoesNotContain("could not connect to server", failure.Message);
        Assert.Equal(BackupFailureCause.DatabaseUnavailable, failure.Cause);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("could not connect to server: Connection refused", entry.Message);
    }

    [Fact]
    public void PhysicalClientFailureWithUnknownOutputIsUnclassifiedAndBounded()
    {
        var logger = new RecordingLogger<PostgreSqlBackupProvider>();
        var result = new PostgreSqlProcessResult(1, [new string('x', 5_000)], false, false, 0);

        var failure = PostgreSqlPhysicalBackupExecutor.ClientFailure(logger, BackupFailureKind.SqlBackupFailed, BackupExecutionStage.BackingUp, "postgres.physical.backup_failed", result);

        Assert.Equal(BackupFailureCause.Unclassified, failure.Cause);
        var output = PostgreSqlPhysicalBackupExecutor.ClientOutput(result);
        Assert.True(output.Length < 1_300, $"The client output grew to {output.Length} characters.");
        Assert.DoesNotContain(output, failure.Message);
        Assert.Contains(output, Assert.Single(logger.Entries).Message);
    }
}
