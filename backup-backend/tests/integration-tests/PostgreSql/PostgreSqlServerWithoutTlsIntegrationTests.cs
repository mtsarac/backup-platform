extern alias AgentCore;

using AgentCore::BackupPlatform.Agent.Core.Backup;
using AgentCore::BackupPlatform.Agent.Core.Restore;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Local;
using BackupPlatform.StorageProviders.Central;
using Microsoft.Extensions.Logging.Abstractions;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.PostgreSql;

namespace BackupPlatform.IntegrationTests.PostgreSql;

[Trait("Category", "PostgreSqlProvider")]
public sealed class PostgreSqlServerWithoutTlsIntegrationTests(PostgreSqlProviderFixture fixture) : IClassFixture<PostgreSqlProviderFixture>
{
    public static TheoryData<bool> TrustSettings => new() { false, true };

    private DatabaseConnectionSettings Encrypted(bool trust) =>
        new(fixture.Settings.Endpoint, new DatabaseConnectionOptions(requireEncryption: true, trustServerCertificate: trust));

    [Theory]
    [MemberData(nameof(TrustSettings))]
    public async Task DiscoveryReportsAServerWithoutTls(bool trust)
    {
        var error = await Assert.ThrowsAsync<DatabaseProviderException>(() =>
            fixture.Backup.DiscoverAsync(Encrypted(trust), fixture.Credential, CancellationToken.None));
        Assert.Equal(DatabaseFailureKind.ServerTlsUnavailable, error.Kind);
    }

    [Theory]
    [MemberData(nameof(TrustSettings))]
    public async Task RestorePreCheckReportsAServerWithoutTls(bool trust)
    {
        var report = await fixture.Restore.PreCheckRestoreAsync(Encrypted(trust), fixture.Credential,
            new RestorePreCheckRequest(fixture.Name(), DatabaseRestoreMode.NewDatabase, false, null), CancellationToken.None);
        var failed = Assert.Single(report.Items, item => item.ReasonCode == PostgreSqlReasons.ServerTlsUnavailable);
        Assert.Equal(BackupPreCheckStatus.Failed, failed.Status);
        Assert.Equal(BackupFailureCause.ServerTlsUnavailable, failed.Cause);
    }

    [Theory]
    [InlineData(RestorePipelinePurpose.Precheck, false)]
    [InlineData(RestorePipelinePurpose.Precheck, true)]
    [InlineData(RestorePipelinePurpose.Execution, false)]
    [InlineData(RestorePipelinePurpose.Execution, true)]
    public async Task RestorePipelineReportsAServerWithoutTls(RestorePipelinePurpose purpose, bool portInHost)
    {
        var tenant = Guid.NewGuid();
        var key = new StorageObjectKey($"{tenant:N}/{Guid.NewGuid():N}/{Guid.NewGuid():N}/{Guid.NewGuid():N}/{ManagedBackupLayout.StagedFileName("source", DateTimeOffset.UtcNow, Guid.NewGuid())}");
        var path = Path.Combine(fixture.DirectoryPath, key.Value.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, [1]);
        var storage = new LocalStorageProvider(new LocalStorageOptions(fixture.DirectoryPath));
        var pipeline = new DatabaseRestorePipeline([fixture.Restore], [storage], NullLogger<DatabaseRestorePipeline>.Instance);
        var endpoint = portInHost ? new DatabaseEndpoint($"localhost:{fixture.Settings.Endpoint.Port}", 5432) : new DatabaseEndpoint("localhost", fixture.Settings.Endpoint.Port);
        var connection = new DatabaseConnectionSettings(endpoint, new DatabaseConnectionOptions(requireEncryption: true, trustServerCertificate: false));
        var request = new DatabaseRestorePipelineRequest(DatabaseEngineId.PostgreSql, connection, fixture.Credential, fixture.Name(),
            DatabaseRestoreMode.NewDatabase, StagingArea.SameHost(fixture.DirectoryPath), tenant,
            [new DatabaseRestorePartRequest { Storage = storage.Id, StorageKey = key, ExpectedSizeBytes = 1, ExpectedChecksum = new ContentChecksum(ChecksumAlgorithm.Sha256, new string('a', 64)) }],
            purpose: purpose);

        var result = await pipeline.RunRestoreAsync(request, null, CancellationToken.None);

        Assert.Equal("ServerTlsUnavailable", result.Failure!.Code);
        Assert.Equal("server_tls_unavailable", result.Failure.ReasonCode);
        var failed = Assert.Single(result.PreCheck, item => item.Status == BackupPreCheckStatus.Failed);
        Assert.Equal("server_tls_unavailable", failed.ReasonCode);
        Assert.Equal(BackupFailureCause.ServerTlsUnavailable, failed.Cause);
    }

    [Fact]
    public async Task BackupPreCheckReportsAServerWithoutTls()
    {
        var report = await fixture.Backup.PreCheckFullBackupAsync(Encrypted(false), fixture.Credential,
            new FullBackupPreCheckRequest("postgres", staging: StagingArea.SameHost(fixture.DirectoryPath)), CancellationToken.None);
        var failed = Assert.Single(report.Items, item => item.ReasonCode == PostgreSqlReasons.ServerTlsUnavailable && item.Status == BackupPreCheckStatus.Failed);
        Assert.Equal(BackupFailureCause.ServerTlsUnavailable, failed.Cause);
    }

    [Fact]
    public async Task EncryptedBackupToCentralStorageReportsTheServerWithoutTls()
    {
        var centralRoot = Directory.CreateDirectory(Path.Combine(fixture.DirectoryPath, "central")).FullName;
        var storage = new CentralStorageProvider(new CentralStorageOptions(centralRoot, "tenant-tls"));
        var pipeline = new DatabaseBackupPipeline([fixture.Backup], [storage], new PassThroughArtifactPreparer(), NullLogger<DatabaseBackupPipeline>.Instance);
        var request = new DatabaseBackupPipelineRequest(DatabaseEngineId.PostgreSql, Encrypted(false), fixture.Credential, "postgres",
            StagingArea.SameHost(fixture.DirectoryPath), storage.Id, new StorageObjectKey("tenant-tls/postgres/source.dump"));

        var result = await pipeline.RunFullBackupAsync(request, null, CancellationToken.None);

        Assert.Equal(DatabaseBackupStatus.Failed, result.Status);
        Assert.Equal(BackupFailureCause.ServerTlsUnavailable, result.Failure!.Cause);
        Assert.Equal(PostgreSqlReasons.ServerTlsUnavailable, result.Failure.ReasonCode);
    }
}
