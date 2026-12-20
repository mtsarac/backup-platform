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

        var metadata = SqlServerChainMetadataReader.Map(row, database);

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
