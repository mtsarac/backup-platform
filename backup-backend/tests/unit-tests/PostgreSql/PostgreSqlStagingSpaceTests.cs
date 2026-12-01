using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.PostgreSql.Backup;

namespace BackupPlatform.UnitTests.PostgreSql;

public sealed class PostgreSqlStagingSpaceTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("bp_pg_space_").FullName;

    public void Dispose() => Directory.Delete(_directory, true);

    private long Free => new AgentStagingDirectory(new AgentPath(_directory)).Inspect().FreeBytes ?? throw new InvalidOperationException("Free space is unknown on this volume.");

    private BackupPreCheckItem? Check(long databaseBytes, double multiplier)
    {
        var items = new List<BackupPreCheckItem>();
        PostgreSqlBackupChecks.CheckStaging(items, StagingArea.SameHost(_directory), databaseBytes, multiplier);
        return items.SingleOrDefault(item => item.CheckId == BackupPreCheckIds.StagingDiskSpace);
    }

    [Fact]
    public void Free_space_below_the_multiple_of_the_database_size_fails_with_needed_and_available_bytes()
    {
        var size = Free;
        var item = Check(size, 2.0);
        Assert.Equal(BackupPreCheckStatus.Failed, item!.Status);
        Assert.Equal(BackupFailureCause.StagingInvalid, item.Cause);
        Assert.Contains($"at least {Math.Ceiling(size * 2.0):0} bytes", item.Message);
        Assert.Contains("bytes free", item.Message);
        Assert.Equal((long)Math.Ceiling(size * 2.0), item.StagingNeededBytes);
        Assert.True(item.StagingAvailableBytes >= 0);
        Assert.True(item.StagingNeededBytes > item.StagingAvailableBytes);
    }

    [Fact]
    public void Free_space_above_the_multiple_passes_and_the_multiplier_is_configurable()
    {
        var quarter = Free / 4;
        Assert.Null(Check(quarter, 2.0));
        Assert.Equal(BackupPreCheckStatus.Failed, Check(quarter, 5.0)!.Status);
    }
}
