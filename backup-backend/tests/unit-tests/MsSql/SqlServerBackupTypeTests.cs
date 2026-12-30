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
    public void AllThreeBackupTypesHaveARegisteredExecutionPath()
    {
        Assert.All(
            [DatabaseBackupType.Full, DatabaseBackupType.Differential, DatabaseBackupType.TransactionLog],
            type => Assert.Equal(type, SqlServerBackupTypes.For(type).Type));
        Assert.Same(SqlServerBackupTypes.For(DatabaseBackupType.Full), SqlServerBackupTypes.For(DatabaseBackupType.Full));
    }

    [Fact]
    public void AnUnregisteredBackupTypeHasNoExecutionPath() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlServerBackupTypes.For((DatabaseBackupType)999));

    [Fact]
    public void TheFullCommandSeamBuildsTheFullDatabaseBackup() =>
        Assert.Equal(
            "BACKUP DATABASE [Sales] TO DISK = N'/var/opt/mssql/bp-staging/a.bak' WITH INIT, NAME = N'BackupPlatform full backup', COPY_ONLY, CHECKSUM, NO_COMPRESSION, STATS = 1;",
            new SqlServerBackupType(DatabaseBackupType.Full).BuildCommand(
                Context(options: Resolution(new AppliedFullBackupOptions(true, true, false), compressionSupported: true))));

    [Fact]
    public void TheDifferentialCommandSeamBuildsTheDifferentialDatabaseBackupWithoutCopyOnly() =>
        Assert.Equal(
            "BACKUP DATABASE [Sales] TO DISK = N'/var/opt/mssql/bp-staging/a.bak' WITH INIT, NAME = N'BackupPlatform differential backup', DIFFERENTIAL, CHECKSUM, NO_COMPRESSION, STATS = 1;",
            new SqlServerBackupType(DatabaseBackupType.Differential).BuildCommand(
                Context(options: Resolution(new AppliedFullBackupOptions(true, true, false), compressionSupported: true))));

    [Fact]
    public void TheFullHeaderMetadataSeamDescribesTheSourceExactlyAsBefore()
    {
        var metadata = new SqlServerBackupType(DatabaseBackupType.Full).HeaderMetadata(Context());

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
        var failure = new SqlServerBackupType(DatabaseBackupType.Full).PreCheck(Context(database: MsSqlTestData.Database(state: SqlServerDatabaseState.Offline)));

        Assert.Equal(SqlServerBackupReasons.DatabaseNotOnline, failure!.ReasonCode);
    }

    [Fact]
    public void TheFullPreCheckRefusesWhenTheServerCannotTakeFullBackups()
    {
        var capabilities = new DatabaseCapabilitySet(
        [
            new DatabaseCapability(SqlServerCapabilityIds.FullBackup, DatabaseCapabilitySupport.Unsupported, "unsupported", "This server cannot take full backups.")
        ]);

        var failure = new SqlServerBackupType(DatabaseBackupType.Full).PreCheck(Context(capabilities: capabilities));

        Assert.Equal(SqlServerBackupReasons.BackupNotSupported, failure!.ReasonCode);
    }

    [Fact]
    public void TheFullPreCheckRefusesAnUnsupportedRequiredOption()
    {
        var failure = new SqlServerBackupType(DatabaseBackupType.Full).PreCheck(Context(options: Resolution(unsupportedRequired: ["compression"])));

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

        var failure = new SqlServerBackupType(DatabaseBackupType.Differential).PreCheck(Context(capabilities: capabilities));

        Assert.Equal(SqlServerBackupReasons.BackupNotSupported, failure!.ReasonCode);
        Assert.Null(new SqlServerBackupType(DatabaseBackupType.Differential).PreCheck(Context()));
    }

    [Fact]
    public void TheLogCommandSeamBuildsTheTransactionLogBackupWithoutCopyOnlyOrDifferential()
    {
        var command = new SqlServerBackupType(DatabaseBackupType.TransactionLog).BuildCommand(
            Context(options: Resolution(new AppliedFullBackupOptions(true, true, false), compressionSupported: true)));

        Assert.Equal(
            "BACKUP LOG [Sales] TO DISK = N'/var/opt/mssql/bp-staging/a.bak' WITH INIT, NAME = N'BackupPlatform transaction log backup', CHECKSUM, NO_COMPRESSION, STATS = 1;",
            command);
        Assert.DoesNotContain("ALTER DATABASE", command, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("COPY_ONLY", command, StringComparison.Ordinal);
        Assert.DoesNotContain("DIFFERENTIAL", command, StringComparison.Ordinal);
    }

    [Fact]
    public void TheLogPreCheckRefusesSimpleRecoveryWithAPlainExplanation()
    {
        var failure = new SqlServerBackupType(DatabaseBackupType.TransactionLog).PreCheck(
            Context(database: MsSqlTestData.Database(recoveryModel: SqlServerRecoveryModel.Simple)));

        Assert.Equal(SqlServerBackupReasons.RecoveryModelSimple, failure!.ReasonCode);
        Assert.Contains("FULL or BULK_LOGGED", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheLogPreCheckRefusesAnUnknownRecoveryModelConservatively()
    {
        var failure = new SqlServerBackupType(DatabaseBackupType.TransactionLog).PreCheck(
            Context(database: MsSqlTestData.Database(recoveryModel: SqlServerRecoveryModel.Unknown)));

        Assert.Equal(SqlServerBackupReasons.RecoveryModelUnknown, failure!.ReasonCode);
    }

    [Theory]
    [InlineData(SqlServerRecoveryModel.Full)]
    [InlineData(SqlServerRecoveryModel.BulkLogged)]
    public void TheLogPreCheckAcceptsFullAndBulkLoggedRecovery(SqlServerRecoveryModel recoveryModel)
    {
        var capabilities = new DatabaseCapabilitySet(
        [
            new DatabaseCapability(SqlServerCapabilityIds.LogBackup, DatabaseCapabilitySupport.Supported, "feature-available", "Log backups are supported.")
        ]);

        Assert.Null(new SqlServerBackupType(DatabaseBackupType.TransactionLog).PreCheck(
            Context(database: MsSqlTestData.Database(recoveryModel: recoveryModel), capabilities: capabilities)));
    }
}
