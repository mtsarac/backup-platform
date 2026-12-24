using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL;
using BackupPlatform.BackupProviders.MSSQL.PreChecks;
using BackupPlatform.BackupProviders.MSSQL.Restore;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;

namespace BackupPlatform.IntegrationTests.MsSql;

[Collection(MsSqlCollection.Name)]
public sealed class MsSqlRestoreVerificationIntegrationTests(MsSqlFixture fixture, ITestOutputHelper output) : IAsyncLifetime
{
    private readonly MsSqlRestoreHarness _harness = new(fixture, new OutputLogger(output));

    private sealed class OutputLogger(ITestOutputHelper output) : ILogger<SqlServerRestoreProvider>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            output.WriteLine($"{logLevel} {eventId.Id}: {formatter(state, exception)}");
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _harness.DisposeAsync();

    private Task<RestoreVerificationReport> VerifyAsync(string name) =>
        _harness.Provider.VerifyDatabaseAsync(fixture.Settings, fixture.Admin, new RestoreVerificationRequest(name), CancellationToken.None);

    private Task<DatabaseDropResult> DropAsync(string name) =>
        _harness.Provider.DropDatabaseAsync(fixture.Settings, fixture.Admin, new DatabaseDropRequest(name, DatabaseDropKind.VerificationDatabase), CancellationToken.None);

    private async Task<string> RestoredVerificationDatabaseAsync()
    {
        var name = _harness.NewVerificationName();
        var request = await _harness.BuildRequestAsync(await _harness.FullBackupAsync(), name, DatabaseRestoreMode.IsolatedVerification);
        var result = await _harness.ExecuteAsync(request);
        Assert.True(result.Status == DatabaseRestoreStatus.Succeeded, MsSqlRestoreHarness.Describe(result));
        return name;
    }

    [Fact]
    public async Task ARealBackupRestoresIntoAVerificationDatabaseVerifiesAndIsDropped()
    {
        var source = await _harness.FullBackupAsync();
        var name = _harness.NewVerificationName();
        var request = await _harness.BuildRequestAsync(source, name, DatabaseRestoreMode.IsolatedVerification);

        var result = await _harness.ExecuteAsync(request);

        Assert.Equal(DatabaseRestoreStatus.Succeeded, result.Status);
        Assert.Equal(DatabaseRestoreTargetState.Online, result.TargetState);
        Assert.False(await _harness.LastRestoreUsedReplaceAsync(name));
        Assert.Equal(MsSqlRestoreHarness.SourceRows, await _harness.CountNotesAsync(name));

        var report = await VerifyAsync(name);

        Assert.True(report.Passed, string.Join("; ", report.Checks.Select(check => $"{check.CheckId}={check.ReasonCode} ({check.Message})")));
        Assert.Equal([RestoreVerificationCheck.DatabaseOnline, RestoreVerificationCheck.Integrity, RestoreVerificationCheck.DataReadable], report.Checks.Select(check => check.CheckId));
        Assert.True(report.UserTableCount >= 1);
        Assert.Equal(report.UserTableCount, report.ReadableTableCount);

        await using var held = await _harness.HoldSessionAsync(name);
        Assert.Equal(new DatabaseDropResult(DatabaseDropOutcome.Dropped), await DropAsync(name));
        Assert.False(await held.IsAliveAsync());
        Assert.Null(await _harness.StateAsync(name));
        Assert.Equal(new DatabaseDropResult(DatabaseDropOutcome.NotFound), await DropAsync(name));
        Assert.Equal(MsSqlRestoreHarness.SourceRows, await _harness.CountNotesAsync(fixture.Source));
    }

    [Fact]
    public async Task ADatabaseInUseIsNotReportedAsACorruptBackup()
    {
        var name = await RestoredVerificationDatabaseAsync();
        await fixture.ExecuteAsync($"ALTER DATABASE {MsSqlRestoreHarness.Quote(name)} SET SINGLE_USER WITH ROLLBACK IMMEDIATE");
        RestoreVerificationReport report;
        await using (var held = await _harness.HoldSessionAsync(name))
        {
            report = await VerifyAsync(name);
        }

        Assert.False(report.Passed);
        Assert.Equal([RestoreVerificationCheck.DatabaseOnline, RestoreVerificationCheck.Integrity], report.Checks.Select(check => check.CheckId));
        Assert.True(report.Checks[0].Passed);
        Assert.NotEqual(SqlServerVerificationReasons.IntegrityCheckFailed, report.Checks[1].ReasonCode);
        var drop = await DropAsync(name);
        Assert.True(drop.Outcome == DatabaseDropOutcome.Dropped, $"drop={drop.Outcome} reason={drop.ReasonCode}");
    }

    [Fact]
    public async Task ADatabaseLeftInRestoringStateIsStillDropped()
    {
        var source = await _harness.FullBackupAsync();
        var name = _harness.NewVerificationName();
        var plan = (await _harness.BuildRequestAsync(source, name, DatabaseRestoreMode.IsolatedVerification)).Plan;
        var statement = SqlServerRestoreCommandBuilder.BuildRestoreDatabase(name, source.ServerPath, plan.Mappings, replace: false, withChecksum: true, stats: false)
            .Replace(", RECOVERY", ", NORECOVERY", StringComparison.Ordinal);
        await fixture.ExecuteCreatingAsync(name, statement);
        Assert.Equal("RESTORING", (await _harness.StateAsync(name))!.Value.State);

        var report = await VerifyAsync(name);
        Assert.Equal(DatabaseDropOutcome.Dropped, (await DropAsync(name)).Outcome);

        var offline = Assert.Single(report.Checks);
        Assert.Equal((RestoreVerificationCheck.DatabaseOnline, false, SqlServerVerificationReasons.DatabaseNotOnline), (offline.CheckId, offline.Passed, offline.ReasonCode));
        Assert.Null(await _harness.StateAsync(name));
    }

    [Fact]
    public Task APageDamagedAfterTheRestoreFailsTheIntegrityCheckAndStopsTheDependentCheck() =>
        DamagedPageFailsTheIntegrityCheckAsync("DATA_PAGE");

    [Fact]
    public Task AnAllocationPageDamagedAfterTheRestoreFailsTheIntegrityCheckAndStopsTheDependentCheck() =>
        DamagedPageFailsTheIntegrityCheckAsync("IAM_PAGE");

    [Fact]
    public Task AnIndexPageDamagedAfterTheRestoreFailsTheIntegrityCheckAndStopsTheDependentCheck() =>
        DamagedPageFailsTheIntegrityCheckAsync("INDEX_PAGE");

    private async Task DamagedPageFailsTheIntegrityCheckAsync(string pageType)
    {
        var name = await RestoredVerificationDatabaseAsync();
        var quoted = MsSqlRestoreHarness.Quote(name);
        var page = (await fixture.QueryAsync(
            $"SELECT TOP (1) allocated_page_file_id, allocated_page_page_id FROM sys.dm_db_database_page_allocations(DB_ID({MsSqlRestoreHarness.Literal(name)}), OBJECT_ID({MsSqlRestoreHarness.Literal($"{quoted}.dbo.Notes")}), NULL, NULL, 'DETAILED') "
            + $"WHERE page_type_desc = N'{pageType}' ORDER BY allocated_page_page_id"))[0];
        await fixture.ExecuteAsync($"ALTER DATABASE {quoted} SET SINGLE_USER WITH ROLLBACK IMMEDIATE");
        await fixture.ExecuteAsync($"DBCC WRITEPAGE({MsSqlRestoreHarness.Literal(name)}, {page[0]}, {page[1]}, 200, 4, 0xDEADBEEF, 1)");
        await fixture.ExecuteAsync($"ALTER DATABASE {quoted} SET OFFLINE WITH ROLLBACK IMMEDIATE");
        await fixture.ExecuteAsync($"ALTER DATABASE {quoted} SET ONLINE");
        await fixture.ExecuteAsync($"ALTER DATABASE {quoted} SET MULTI_USER");

        var report = await VerifyAsync(name);

        Assert.False(report.Passed);
        Assert.Equal([RestoreVerificationCheck.DatabaseOnline, RestoreVerificationCheck.Integrity], report.Checks.Select(check => check.CheckId));
        Assert.Equal((true, false), (report.Checks[0].Passed, report.Checks[1].Passed));
        Assert.Equal(SqlServerVerificationReasons.IntegrityCheckFailed, report.Checks[1].ReasonCode);
        Assert.Null(report.UserTableCount);
        Assert.Equal(DatabaseDropOutcome.Dropped, (await DropAsync(name)).Outcome);
    }

    [Fact]
    public async Task VerifyingAMissingDatabaseIsAFailedFirstCheck()
    {
        var report = await VerifyAsync(RestoreDatabaseNames.NewVerificationName());

        var check = Assert.Single(report.Checks);
        Assert.Equal((RestoreVerificationCheck.DatabaseOnline, false, SqlServerVerificationReasons.DatabaseNotOnline), (check.CheckId, check.Passed, check.ReasonCode));
    }

    [Fact]
    public async Task ReservedNamesAreRefusedByEveryModeAndNothingIsCreated()
    {
        var source = await _harness.FullBackupAsync();
        var verification = RestoreDatabaseNames.NewVerificationName();
        var valid = await _harness.BuildRequestAsync(source, _harness.NewVerificationName(), DatabaseRestoreMode.IsolatedVerification);

        var newOnReserved = await _harness.Provider.PreCheckRestoreAsync(fixture.Settings, fixture.Admin,
            new RestorePreCheckRequest(verification, DatabaseRestoreMode.NewDatabase, false, source.SizeBytes), CancellationToken.None);
        var verificationOnOrdinary = await _harness.Provider.PreCheckRestoreAsync(fixture.Settings, fixture.Admin,
            new RestorePreCheckRequest(_harness.NewName("ordinary"), DatabaseRestoreMode.IsolatedVerification, false, source.SizeBytes), CancellationToken.None);
        var hijack = new DatabaseRestoreRequest(verification, [new DatabaseRestoreStep(source.ServerPath, valid.Steps[0].Inspection)], DatabaseRestoreMode.NewDatabase, false, valid.Plan);
        var executed = await _harness.ExecuteAsync(hijack);

        foreach (var report in new[] { newOnReserved, verificationOnOrdinary })
            Assert.Contains(report.Items, item => item.CheckId == SqlServerRestoreCheckIds.TargetProtected && item.Status == BackupPreCheckStatus.Failed && item.ReasonCode == RestoreReasonCodes.TargetProtected);
        Assert.Equal(DatabaseRestoreStatus.Failed, executed.Status);
        Assert.Equal(RestoreReasonCodes.TargetProtected, executed.Failure!.ReasonCode);
        Assert.Equal(DatabaseRestoreTargetState.NotModified, executed.TargetState);
        Assert.Null(await _harness.StateAsync(verification));
    }

    [Fact]
    public async Task AVerificationRestoreNeverRestoresOverAnExistingDatabase()
    {
        var name = _harness.NewVerificationName();
        var request = await _harness.BuildRequestAsync(await _harness.FullBackupAsync(), name, DatabaseRestoreMode.IsolatedVerification);
        await fixture.ExecuteCreatingAsync(name, $"CREATE DATABASE {MsSqlRestoreHarness.Quote(name)}");
        await _harness.ExecuteInAsync(name, "CREATE TABLE dbo.Marker (Id int)");

        var result = await _harness.ExecuteAsync(request);

        Assert.Equal(DatabaseRestoreStatus.Failed, result.Status);
        Assert.Equal(RestoreReasonCodes.TargetDatabaseExists, result.Failure!.ReasonCode);
        Assert.Equal(DatabaseRestoreTargetState.NotModified, result.TargetState);
        Assert.True(await _harness.TableExistsAsync(name, "Marker"));
        Assert.Null(await _harness.LastRestoreUsedReplaceAsync(name));
    }

    [Fact]
    public async Task OnlyTheVerificationKindCanBeDropped()
    {
        var result = await _harness.Provider.DropDatabaseAsync(fixture.Settings, fixture.Admin,
            new DatabaseDropRequest("bp_old_0123456789abcdef0123456789abcdef", DatabaseDropKind.RollbackCopy), CancellationToken.None);

        Assert.Equal(new DatabaseDropResult(DatabaseDropOutcome.Failed, SqlServerVerificationReasons.UnsupportedKind), result);
    }
}
