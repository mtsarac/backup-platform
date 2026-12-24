using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL;
using BackupPlatform.BackupProviders.MSSQL.Backup;
using BackupPlatform.BackupProviders.MSSQL.Restore;
using Microsoft.Extensions.Logging.Abstractions;

namespace BackupPlatform.IntegrationTests.MsSql;

[Collection(MsSqlCollection.Name)]
public sealed class MsSqlDifferentialBackupIntegrationTests(MsSqlFixture fixture) : IAsyncLifetime
{
    private readonly MsSqlRestoreHarness _restore = new(fixture);
    private readonly SqlServerBackupProvider _provider = new(NullLogger<SqlServerBackupProvider>.Instance);
    private readonly List<string> _files = [];
    private string _source = string.Empty;

    public async Task InitializeAsync()
    {
        _source = $"bp_it_diff_{fixture.Suffix}_{Guid.NewGuid().ToString("N")[..8]}";
        await fixture.CreateScratchDatabaseAsync(_source);
        await fixture.ExecuteAsync($"CREATE TABLE [{_source}].dbo.Notes (Id int IDENTITY PRIMARY KEY, Body nvarchar(400) NOT NULL)");
        await InsertAsync(10);
    }

    public async Task DisposeAsync()
    {
        await _restore.DisposeAsync();
        foreach (var file in _files)
        {
            new AgentStagingDirectory(fixture.Staging.AgentDirectory).TryDeleteFile(file);
        }
    }

    [Fact]
    public async Task Two_differentials_off_the_same_full_are_each_restorable_and_the_second_is_not_based_on_the_first()
    {
        var full = await BackupAsync(DatabaseBackupType.Full);
        await InsertAsync(5);
        var first = await BackupAsync(DatabaseBackupType.Differential);
        await InsertAsync(7);
        var second = await BackupAsync(DatabaseBackupType.Differential);
        Assert.Equal(DatabaseBackupTypeNames.Full, full.ChainMetadata!.BackupType);
        Assert.Equal(DatabaseBackupTypeNames.Differential, first.ChainMetadata!.BackupType);
        Assert.Equal(DatabaseBackupTypeNames.Differential, second.ChainMetadata!.BackupType);
        Assert.Equal(full.ChainMetadata.FirstLsn, first.ChainMetadata.DifferentialBaseLsn);
        Assert.Equal(full.ChainMetadata.FirstLsn, second.ChainMetadata.DifferentialBaseLsn);
        Assert.Equal(first.ChainMetadata.DifferentialBaseLsn, second.ChainMetadata.DifferentialBaseLsn);

        Assert.Equal(15, await RestoreAndCountAsync(full, first));
        Assert.Equal(22, await RestoreAndCountAsync(full, second));
    }

    [Fact]
    public async Task A_differential_needs_a_conventional_full_base()
    {
        var result = await _provider.ExecuteFullBackupAsync(fixture.Settings, fixture.Admin,
            new FullBackupRequest(_source, fixture.Staging, TrackFile("diff-without-base"),
                new FullBackupOptions(checksum: BackupOptionMode.Required), type: DatabaseBackupType.Differential), null, CancellationToken.None);

        Assert.Equal(FullBackupStatus.Failed, result.Status);
        Assert.Equal(BackupFailureKind.SqlBackupFailed, result.Failure!.Kind);
    }

    private async Task<FullBackupResult> BackupAsync(DatabaseBackupType type)
    {
        var result = await _provider.ExecuteFullBackupAsync(fixture.Settings, fixture.Admin,
            new FullBackupRequest(_source, fixture.Staging, TrackFile(type == DatabaseBackupType.Full ? "diff-full" : "diff-delta"),
                new FullBackupOptions(checksum: BackupOptionMode.Required), type: type), null, CancellationToken.None);
        Assert.True(result.Status == FullBackupStatus.Succeeded, $"{result.Failure?.ReasonCode}: {result.Failure?.Message}");
        return result;
    }

    private string TrackFile(string tag)
    {
        var name = fixture.StagedFileName(tag);
        _files.Add(name);
        return name;
    }

    private Task InsertAsync(int count) =>
        fixture.ExecuteAsync($"INSERT [{_source}].dbo.Notes (Body) SELECT TOP ({count}) N'row' FROM sys.all_columns");

    private async Task<int> RestoreAndCountAsync(FullBackupResult full, FullBackupResult differential)
    {
        var target = _restore.NewName("diff");
        var inspectedFull = await _restore.Provider.InspectBackupAsync(
            fixture.Settings, fixture.Admin, new RestoreInspectionRequest(full.StagedFile!.ServerPath, false), CancellationToken.None);
        Assert.True(inspectedFull.Failure is null, inspectedFull.Failure?.Message);
        var anchor = inspectedFull.Inspection!;
        var differentialInspection = anchor with { Header = anchor.Header with { Kind = RestoreBackupKind.Differential } };
        var planned = await _restore.Provider.PlanRestoreAsync(fixture.Settings, fixture.Admin,
            new RestorePlanRequest(target, DatabaseRestoreMode.NewDatabase, false, inspectedFull.Inspection!), CancellationToken.None);
        Assert.True(planned.Plan is not null, "Restore planning failed for the conventional full.");
        var request = new DatabaseRestoreRequest(target,
            [
                new DatabaseRestoreStep(full.StagedFile.ServerPath, inspectedFull.Inspection!),
                new DatabaseRestoreStep(differential.StagedFile!.ServerPath, differentialInspection)
            ],
            DatabaseRestoreMode.NewDatabase, false, planned.Plan);
        var result = await _restore.ExecuteAsync(request);
        Assert.Equal(DatabaseRestoreStatus.Succeeded, result.Status);
        return await _restore.CountNotesAsync(target);
    }
}
