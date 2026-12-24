using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL.Restore;

namespace BackupPlatform.UnitTests.MsSql;

public sealed class SqlServerRestoreSequenceTests
{
    private static readonly DatabaseServerPath FullFile = new("/var/opt/mssql/staging/full.bak");
    private static readonly DatabaseServerPath DifferentialFile = new("/var/opt/mssql/staging/diff.bak");
    private static readonly DatabaseServerPath LogFile = new("/var/opt/mssql/staging/log1.trn");
    private static readonly DatabaseServerPath SecondLogFile = new("/var/opt/mssql/staging/log2.trn");

    private static readonly DateTimeOffset Start = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    private static RestoreBackupInspection Inspection(RestoreBackupKind kind, DateTimeOffset finishedAt, bool bulkLogged = false) =>
        new(
            new RestoreBackupHeader("Sales", kind, new Version(16, 0, 1000), "SOURCE", 160, "Latin1_General_CI_AS",
                finishedAt.AddMinutes(-1).DateTime, finishedAt.DateTime, 1, 100, false, true, false, false, Guid.NewGuid(),
                HasBulkLoggedData: bulkLogged),
            [new RestoreBackupFile("Sales", "/source/Sales.mdf", RestoreFileKind.Data, "PRIMARY", 100)],
            true, null, null);

    private static RestorePlan Plan() => new(
        [new RestoreFileMapping("Sales", RestoreFileKind.Data, "/source/Sales.mdf", new DatabaseServerPath("/target/Sales.mdf"), 100, "PRIMARY")],
        new RestoreTargetInfo(new DatabaseInstanceInfo(DatabaseEngineId.MsSql, "TARGET", null, "16.0", "Developer", "Linux"),
            new DatabaseServerPath("/target"), new DatabaseServerPath("/target"), false, null));

    private static DatabaseRestoreRequest Request(params DatabaseRestoreStep[] steps) => new(
        "SalesRestored", steps, DatabaseRestoreMode.NewDatabase, false, Plan());

    private static DatabaseRestoreStep Step(DatabaseServerPath file, RestoreBackupKind kind, DateTimeOffset finishedAt, bool bulkLogged = false) =>
        new(file, Inspection(kind, finishedAt, bulkLogged));

    [Fact]
    public void AFullOnlyRestoreRecovers()
    {
        var sequence = SqlServerRestoreExecutor.Prepare(Request(Step(FullFile, RestoreBackupKind.Database, Start.AddHours(1))));

        var statement = Assert.Single(sequence.Steps);
        Assert.Contains("RECOVERY", statement.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("NORECOVERY", statement.Sql, StringComparison.Ordinal);
        Assert.Null(sequence.PreCheckFailure);
    }

    [Fact]
    public void ADifferentialEndpointKeepsTheFullInRestoringThenRecovers()
    {
        var sequence = SqlServerRestoreExecutor.Prepare(Request(
            Step(FullFile, RestoreBackupKind.Database, Start.AddHours(1)),
            Step(DifferentialFile, RestoreBackupKind.Differential, Start.AddHours(2))));

        Assert.Equal(2, sequence.Steps.Count);
        Assert.Contains("NORECOVERY", sequence.Steps[0].Sql, StringComparison.Ordinal);
        Assert.Contains("RESTORE DATABASE", sequence.Steps[0].Sql, StringComparison.Ordinal);
        Assert.Contains("RECOVERY", sequence.Steps[1].Sql, StringComparison.Ordinal);
        Assert.Contains("RESTORE DATABASE", sequence.Steps[1].Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("MOVE", sequence.Steps[1].Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void ALogSequenceRestoresEveryLogButTheLastWithoutRecoveryAndStopsOnlyInTheLast()
    {
        var stopAt = Start.AddHours(3).AddMinutes(20);
        var request = Request(
            Step(FullFile, RestoreBackupKind.Database, Start.AddHours(1)),
            Step(DifferentialFile, RestoreBackupKind.Differential, Start.AddHours(2)),
            Step(LogFile, RestoreBackupKind.TransactionLog, Start.AddHours(3)),
            Step(SecondLogFile, RestoreBackupKind.TransactionLog, Start.AddHours(4))) with { StopAt = stopAt };

        var sequence = SqlServerRestoreExecutor.Prepare(request);

        Assert.Equal(4, sequence.Steps.Count);
        Assert.All(sequence.Steps.Take(3), statement => Assert.Contains("NORECOVERY", statement.Sql, StringComparison.Ordinal));
        Assert.Contains("RECOVERY", sequence.Steps[3].Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("STOPAT", sequence.Steps[2].Sql, StringComparison.Ordinal);
        Assert.Contains("STOPAT = N'2026-12-20T13:20:00'", sequence.Steps[3].Sql, StringComparison.Ordinal);
        Assert.All(sequence.Steps.Skip(2), statement => Assert.Equal(RestoreBackupKind.TransactionLog, statement.Kind));
    }

    [Fact]
    public void AnInteriorOfABulkLoggedLogIsRefusedBeforeAnyRestoreIsIssued()
    {
        var logFinished = Start.AddHours(4);
        var request = Request(
            Step(FullFile, RestoreBackupKind.Database, Start.AddHours(1)),
            Step(LogFile, RestoreBackupKind.TransactionLog, logFinished, bulkLogged: true)) with { StopAt = Start.AddHours(3) };

        var sequence = SqlServerRestoreExecutor.Prepare(request);

        Assert.Empty(sequence.Steps);
        Assert.NotNull(sequence.PreCheckFailure);
        Assert.Equal(RestoreFailureKind.PreCheckFailed, sequence.PreCheckFailure.Kind);
        Assert.Equal(SqlServerRestoreReasons.BulkLoggedInteriorUnsupported, sequence.PreCheckFailure.ReasonCode);
    }

    [Fact]
    public void TheEndpointOfABulkLoggedLogIsRecovered()
    {
        var logFinished = Start.AddHours(4);
        var request = Request(
            Step(FullFile, RestoreBackupKind.Database, Start.AddHours(1)),
            Step(LogFile, RestoreBackupKind.TransactionLog, logFinished, bulkLogged: true)) with { StopAt = logFinished };

        var sequence = SqlServerRestoreExecutor.Prepare(request);

        Assert.Null(sequence.PreCheckFailure);
        Assert.Equal(2, sequence.Steps.Count);
        Assert.Contains("STOPAT", sequence.Steps[1].Sql, StringComparison.Ordinal);
        Assert.Contains("RECOVERY", sequence.Steps[1].Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void TheStopTimeIsWrittenOnTheClockOfTheSource()
    {
        var stopAt = Start.AddHours(1).AddMinutes(30).ToOffset(TimeSpan.FromHours(3));
        var request = Request(
            Step(FullFile, RestoreBackupKind.Database, Start.AddHours(4)),
            Step(LogFile, RestoreBackupKind.TransactionLog, Start.AddHours(6))) with { StopAt = stopAt };

        var sequence = SqlServerRestoreExecutor.Prepare(request);

        Assert.Contains("STOPAT = N'2026-12-20T14:30:00'", sequence.Steps[1].Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void ABulkLoggedInteriorIsJudgedOnTheClockOfTheSource()
    {
        var request = Request(
            Step(FullFile, RestoreBackupKind.Database, Start.AddHours(4)),
            Step(LogFile, RestoreBackupKind.TransactionLog, Start.AddHours(6), bulkLogged: true))
            with { StopAt = Start.AddHours(2).ToOffset(TimeSpan.FromHours(3)) };

        var sequence = SqlServerRestoreExecutor.Prepare(request);

        Assert.Equal(SqlServerRestoreReasons.BulkLoggedInteriorUnsupported, sequence.PreCheckFailure?.ReasonCode);
    }

    [Fact]
    public void AnEarlierBulkLoggedLogIsRestoredWholeAndNeverRefusesTheStopTimeOfALaterLog()
    {
        var request = Request(
            Step(FullFile, RestoreBackupKind.Database, Start.AddHours(1)),
            Step(LogFile, RestoreBackupKind.TransactionLog, Start.AddHours(3), bulkLogged: true),
            Step(SecondLogFile, RestoreBackupKind.TransactionLog, Start.AddHours(4))) with { StopAt = Start.AddHours(2).AddMinutes(30) };

        var sequence = SqlServerRestoreExecutor.Prepare(request);

        Assert.Null(sequence.PreCheckFailure);
        Assert.Contains("STOPAT", sequence.Steps[2].Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void AStopTimeWithAFractionOfASecondIsRefusedAndNeverCut()
    {
        var request = Request(
            Step(FullFile, RestoreBackupKind.Database, Start.AddHours(1)),
            Step(LogFile, RestoreBackupKind.TransactionLog, Start.AddHours(3))) with { StopAt = Start.AddHours(2).AddMilliseconds(500) };

        Assert.Throws<ArgumentException>(() => SqlServerRestoreExecutor.Prepare(request));
    }
}
