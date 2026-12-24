using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL;
using BackupPlatform.BackupProviders.MSSQL.Backup;
using Microsoft.Extensions.Logging.Abstractions;

namespace BackupPlatform.IntegrationTests.MsSql;

[Collection(MsSqlCollection.Name)]
public sealed class MsSqlLogBackupIntegrationTests(MsSqlFixture fixture) : IAsyncLifetime
{
    private readonly SqlServerBackupProvider _provider = new(NullLogger<SqlServerBackupProvider>.Instance);
    private readonly List<string> _files = [];
    private string _source = string.Empty;

    public async Task InitializeAsync()
    {
        _source = $"bp_it_log_{fixture.Suffix}_{Guid.NewGuid().ToString("N")[..8]}";
        await fixture.CreateScratchDatabaseAsync(_source);
        await fixture.ExecuteAsync($"CREATE TABLE [{_source}].dbo.Notes (Id int IDENTITY PRIMARY KEY, Body nvarchar(400) NOT NULL)");
        await fixture.ExecuteAsync($"ALTER DATABASE [{_source}] SET RECOVERY FULL");
    }

    public async Task DisposeAsync()
    {
        foreach (var file in _files)
        {
            new AgentStagingDirectory(fixture.Staging.AgentDirectory).TryDeleteFile(file);
        }
    }

    [Fact]
    public async Task A_log_after_a_full_records_the_log_header_metadata()
    {
        var full = await BackupAsync(DatabaseBackupType.Full, "log-full");
        await InsertAsync(5);
        var log = await BackupAsync(DatabaseBackupType.TransactionLog, "log-delta");

        Assert.Equal(DatabaseBackupTypeNames.Full, full.ChainMetadata!.BackupType);
        Assert.Equal(DatabaseBackupTypeNames.TransactionLog, log.ChainMetadata!.BackupType);
        Assert.True(log.ChainMetadata.FirstLsn <= full.ChainMetadata.LastLsn, "The log does not cover the full's last LSN.");
        Assert.True(log.ChainMetadata.LastLsn > full.ChainMetadata.LastLsn, "The log does not move coverage forward.");
        Assert.Equal(full.ChainMetadata.DatabaseFamilyId, log.ChainMetadata.DatabaseFamilyId);
        Assert.Equal(full.ChainMetadata.RecoveryForkId, log.ChainMetadata.RecoveryForkId);
        Assert.NotNull(log.ChainMetadata.LastValidRestoreTime);
        Assert.Equal("Full", log.ChainMetadata.RecoveryModel);
    }

    [Fact]
    public async Task A_log_under_simple_recovery_is_refused_and_the_model_is_unchanged()
    {
        await fixture.ExecuteAsync($"ALTER DATABASE [{_source}] SET RECOVERY SIMPLE");
        await BackupAsync(DatabaseBackupType.Full, "simple-full");

        var result = await _provider.ExecuteFullBackupAsync(fixture.Settings, fixture.Admin,
            new FullBackupRequest(_source, fixture.Staging, TrackFile("simple-log"),
                new FullBackupOptions(checksum: BackupOptionMode.Required), type: DatabaseBackupType.TransactionLog), null, CancellationToken.None);

        Assert.Equal(FullBackupStatus.Failed, result.Status);
        Assert.Equal(SqlServerBackupReasons.RecoveryModelSimple, result.Failure!.ReasonCode);
        var rows = await fixture.QueryAsync($"SELECT recovery_model_desc FROM sys.databases WHERE name = N'{_source}'");
        Assert.Equal("SIMPLE", Assert.IsType<string>(Assert.Single(rows)[0]));
    }

    private async Task<FullBackupResult> BackupAsync(DatabaseBackupType type, string tag)
    {
        var result = await _provider.ExecuteFullBackupAsync(fixture.Settings, fixture.Admin,
            new FullBackupRequest(_source, fixture.Staging, TrackFile(tag),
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
}
