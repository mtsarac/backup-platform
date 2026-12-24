using System.Text.Json;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL.Backup;
using BackupPlatform.BackupProviders.MSSQL.Discovery;
using BackupPlatform.Contracts.Backups;

namespace BackupPlatform.UnitTests.Backup;

public sealed class SqlServerChainMetadataTests
{
    private static readonly decimal ExactLsn = 123456789012345678901234m;
    private static readonly Guid Family = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid Fork = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");
    private static readonly DateTime Finish = new(2026, 12, 20, 9, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void Map_keeps_the_exact_lsn_values_and_the_chain_identifiers_from_the_header()
    {
        var database = new SqlServerDatabaseInfo(7, "Sales", SqlServerDatabaseState.Online, 0, SqlServerUserAccess.MultiUser,
            SqlServerRecoveryModel.Full, null, SqlServerSystemDatabase.None, false, false, false);
        var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["DatabaseName"] = "Sales",
            ["BackupType"] = 1,
            ["FirstLSN"] = ExactLsn,
            ["LastLSN"] = ExactLsn + 10,
            ["DatabaseBackupLSN"] = ExactLsn - 1,
            ["DifferentialBaseLSN"] = ExactLsn - 2,
            ["FamilyGUID"] = Family,
            ["RecoveryForkID"] = Fork,
            ["ForkPointLSN"] = ExactLsn - 3,
            ["BackupFinishDate"] = Finish,
            ["LastValidRestoreTime"] = Finish.AddMinutes(-1),
            ["HasBulkLoggedData"] = true,
            ["IsCopyOnly"] = true
        };

        var metadata = SqlServerChainMetadataReader.Map(row, database, Clock(0, Finish.AddMinutes(-2)), Clock(0, Finish.AddSeconds(5)));

        Assert.Equal(DatabaseBackupTypeNames.Full, metadata.BackupType);
        Assert.Equal(ExactLsn, metadata.FirstLsn);
        Assert.Equal(ExactLsn + 10, metadata.LastLsn);
        Assert.Equal(ExactLsn - 1, metadata.AnchorBaseLsn);
        Assert.Equal(ExactLsn - 2, metadata.DifferentialBaseLsn);
        Assert.Equal(ExactLsn - 3, metadata.ForkPointLsn);
        Assert.Equal(Family, metadata.DatabaseFamilyId);
        Assert.Equal(Fork, metadata.RecoveryForkId);
        Assert.Equal("Full", metadata.RecoveryModel);
        Assert.True(metadata.HasBulkLoggedData);
        Assert.True(metadata.IsCopyOnly);
        Assert.Equal("Sales", metadata.DatabaseName);
        Assert.Equal(new DateTimeOffset(Finish), metadata.BackupFinishedAt);
        Assert.Equal(new DateTimeOffset(Finish.AddMinutes(-1)), metadata.LastValidRestoreTime);
        Assert.NotEqual(ExactLsn, (decimal)(double)ExactLsn);
    }

    [Theory]
    [InlineData(180, 180, "09:30:00", "06:29:50", "06:30:00", "06:30:00", 180)]
    [InlineData(-300, -300, "09:30:00", "14:29:50", "14:30:00", "14:30:00", -300)]
    [InlineData(120, 60, "02:59:59", "00:59:50", "01:00:01", "00:59:59", 120)]
    [InlineData(120, 60, "02:00:00", "00:59:50", "01:00:01", "01:00:00", 60)]
    [InlineData(60, 120, "01:59:59", "00:59:50", "01:00:01", "00:59:59", 60)]
    [InlineData(60, 120, "03:00:00", "00:59:50", "01:00:01", "01:00:00", 120)]
    public void Map_turns_the_local_times_of_the_source_into_utc(int offsetBefore, int offsetAfter, string localFinish,
        string utcBefore, string utcAfter, string expectedUtc, int expectedOffset)
    {
        var finish = At(localFinish);
        var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["DatabaseName"] = "Sales", ["BackupType"] = 2, ["FirstLSN"] = 1m, ["LastLSN"] = 2m,
            ["BackupFinishDate"] = finish, ["LastValidRestoreTime"] = finish.AddSeconds(-30)
        };

        var metadata = SqlServerChainMetadataReader.Map(row, Database(), Clock(offsetBefore, At(utcBefore)), Clock(offsetAfter, At(utcAfter)));

        Assert.Equal(new DateTimeOffset(At(expectedUtc), TimeSpan.Zero), metadata.BackupFinishedAt);
        Assert.Equal(TimeSpan.Zero, metadata.BackupFinishedAt.Offset);
        Assert.Equal(metadata.BackupFinishedAt.AddSeconds(-30), metadata.LastValidRestoreTime);
        Assert.Equal(expectedOffset, metadata.SourceUtcOffsetMinutes);
    }

    [Theory]
    [InlineData(120, 60, "02:15:00", "00:10:00", "01:15:01", "01:15:00", 60)]
    [InlineData(60, 120, "03:05:00", "00:50:00", "01:05:01", "01:05:00", 120)]
    [InlineData(60, 120, "01:55:00", "23:50:00", "00:55:01", "00:55:00", 60)]
    [InlineData(120, 60, "02:55:00", "23:50:00", "00:55:01", "00:55:00", 120)]
    public void Map_places_a_long_backup_over_a_change_of_the_clock_by_the_clock_read_right_after_it(int offsetBefore, int offsetAfter,
        string localFinish, string utcBefore, string utcAfter, string expectedUtc, int expectedOffset)
    {
        var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["DatabaseName"] = "Sales", ["BackupType"] = 1, ["FirstLSN"] = 1m, ["LastLSN"] = 2m, ["BackupFinishDate"] = At(localFinish)
        };

        var metadata = SqlServerChainMetadataReader.Map(row, Database(), Clock(offsetBefore, At(utcBefore)), Clock(offsetAfter, At(utcAfter)));

        Assert.Equal(new DateTimeOffset(At(expectedUtc), TimeSpan.Zero), metadata.BackupFinishedAt);
        Assert.Equal(expectedOffset, metadata.SourceUtcOffsetMinutes);
    }

    private static DateTime At(string time) => Finish.Date + TimeSpan.Parse(time, System.Globalization.CultureInfo.InvariantCulture);

    private static SqlServerClock Clock(int offsetMinutes, DateTime utc) => new(offsetMinutes, utc);

    private static SqlServerDatabaseInfo Database() => new(7, "Sales", SqlServerDatabaseState.Online, 0, SqlServerUserAccess.MultiUser,
        SqlServerRecoveryModel.Full, null, SqlServerSystemDatabase.None, false, false, false);

    [Fact]
    public void The_wire_contract_round_trips_the_exact_lsn_as_decimal()
    {
        var request = new BackupTaskCompletionRequest
        {
            Status = "Succeeded",
            Artifact = new BackupTaskArtifact
            {
                Chain = new BackupChainMetadata
                {
                    BackupType = DatabaseBackupTypeNames.Full,
                    FirstLsn = ExactLsn,
                    LastLsn = ExactLsn + 10,
                    BackupFinishedAt = new DateTimeOffset(Finish),
                    DatabaseName = "Sales"
                }
            }
        };

        var json = JsonSerializer.Serialize(request);
        var restored = JsonSerializer.Deserialize<BackupTaskCompletionRequest>(json);

        Assert.Contains("123456789012345678901234", json);
        Assert.Equal(ExactLsn, restored!.Artifact!.Chain!.FirstLsn);
        Assert.Equal(ExactLsn + 10, restored.Artifact.Chain.LastLsn);
        Assert.NotEqual(ExactLsn, (decimal)(double)ExactLsn);
    }
}
