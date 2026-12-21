using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL.Backup;
using BackupPlatform.BackupProviders.MSSQL.Capabilities;
using BackupPlatform.BackupProviders.MSSQL.Discovery;

namespace BackupPlatform.UnitTests.MsSql;

public sealed class SqlServerBackupTypeTests
{
    private static readonly DatabaseServerPath ServerFile = new("/var/opt/mssql/bp-staging/a.bak");

    private static SqlServerBackupContext Context(
        SqlServerDatabaseInfo? database = null,
        DatabaseCapabilitySet? capabilities = null,
        SqlServerOptionResolution? options = null) =>
        new("Sales", ServerFile, MsSqlTestData.Instance(), database ?? MsSqlTestData.Database(),
            capabilities ?? DatabaseCapabilitySet.Empty, options ?? Resolution());

    private static SqlServerOptionResolution Resolution(
        AppliedFullBackupOptions? applied = null,
        IReadOnlyList<string>? unsupportedRequired = null,
        bool compressionSupported = false) =>
        new(new BackupOptionsOutcome(FullBackupOptions.None, applied ?? new AppliedFullBackupOptions(false, false, false)),
            [], unsupportedRequired ?? [], compressionSupported);

    [Fact]
    public void FullAndDifferentialAreTheRegisteredExecutionPaths()
    {
        Assert.Equal([DatabaseBackupType.Full, DatabaseBackupType.Differential], SqlServerBackupTypes.RegisteredTypes.Select(type => type.Type).Order());
        Assert.Same(SqlServerBackupTypes.For(DatabaseBackupType.Full), SqlServerBackupTypes.For(DatabaseBackupType.Full));
        Assert.Same(SqlServerBackupTypes.For(DatabaseBackupType.Differential), SqlServerBackupTypes.For(DatabaseBackupType.Differential));
    }

    [Fact]
    public void AnUnregisteredBackupTypeHasNoExecutionPath() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlServerBackupTypes.For((DatabaseBackupType)999));

    [Fact]
    public void TheFullCommandSeamBuildsTheFullDatabaseBackup() =>
        Assert.Equal(
            "BACKUP DATABASE [Sales] TO DISK = N'/var/opt/mssql/bp-staging/a.bak' WITH INIT, NAME = N'BackupPlatform full backup', COPY_ONLY, CHECKSUM, NO_COMPRESSION, STATS = 1;",
            new SqlServerFullBackupType().BuildCommand(
                Context(options: Resolution(new AppliedFullBackupOptions(true, true, false), compressionSupported: true))));

    [Fact]
    public void TheDifferentialCommandSeamBuildsTheDifferentialDatabaseBackupWithoutCopyOnly() =>
        Assert.Equal(
            "BACKUP DATABASE [Sales] TO DISK = N'/var/opt/mssql/bp-staging/a.bak' WITH INIT, NAME = N'BackupPlatform differential backup', DIFFERENTIAL, CHECKSUM, NO_COMPRESSION, STATS = 1;",
            new SqlServerDifferentialBackupType().BuildCommand(
                Context(options: Resolution(new AppliedFullBackupOptions(true, true, false), compressionSupported: true))));

    [Fact]
    public void TheFullHeaderMetadataSeamDescribesTheSourceExactlyAsBefore()
    {
        var metadata = new SqlServerFullBackupType().HeaderMetadata(Context());

        Assert.Equal(DatabaseEngineId.MsSql, metadata.Instance.Engine);
        Assert.Equal("Sales", metadata.DatabaseName);
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["recovery-model"] = "full",
                ["compatibility-level"] = "160",
                ["transparent-data-encryption"] = "disabled",
                ["user-access"] = "multi-user",
                ["edition"] = "Enterprise Edition (64-bit)",
                ["host-platform"] = "linux"
            },
            metadata.Details);
    }

    [Fact]
    public void TheFullPreCheckRefusesAnOfflineDatabase()
    {
        var failure = new SqlServerFullBackupType().PreCheck(Context(database: MsSqlTestData.Database(state: SqlServerDatabaseState.Offline)));

        Assert.Equal(SqlServerBackupReasons.DatabaseNotOnline, failure!.ReasonCode);
    }

    [Fact]
    public void TheFullPreCheckRefusesWhenTheServerCannotTakeFullBackups()
    {
        var capabilities = new DatabaseCapabilitySet(
        [
            new DatabaseCapability(SqlServerCapabilityIds.FullBackup, DatabaseCapabilitySupport.Unsupported, "unsupported", "This server cannot take full backups.")
        ]);

        var failure = new SqlServerFullBackupType().PreCheck(Context(capabilities: capabilities));

        Assert.Equal(SqlServerBackupReasons.BackupNotSupported, failure!.ReasonCode);
    }

    [Fact]
    public void TheFullPreCheckRefusesAnUnsupportedRequiredOption()
    {
        var failure = new SqlServerFullBackupType().PreCheck(Context(options: Resolution(unsupportedRequired: ["compression"])));

        Assert.Equal(SqlServerBackupReasons.RequiredOptionUnsupported, failure!.ReasonCode);
        Assert.Contains("compression", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheDifferentialPreCheckRefusesWhenTheServerCannotTakeDifferentialBackups()
    {
        var capabilities = new DatabaseCapabilitySet(
        [
            new DatabaseCapability(SqlServerCapabilityIds.DifferentialBackup, DatabaseCapabilitySupport.Unsupported, "unsupported", "This server cannot take differential backups.")
        ]);

        var failure = new SqlServerDifferentialBackupType().PreCheck(Context(capabilities: capabilities));

        Assert.Equal(SqlServerBackupReasons.BackupNotSupported, failure!.ReasonCode);
        Assert.Null(new SqlServerDifferentialBackupType().PreCheck(Context()));
    }
}
