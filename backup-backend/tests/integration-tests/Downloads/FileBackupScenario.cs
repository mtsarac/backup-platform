using System.Text;
using BackupPlatform.BackupProviders.FileSystem;
using BackupPlatform.Domain.Backups;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BackupPlatform.IntegrationTests;

internal sealed class FileBackupScenario : IAsyncDisposable
{
    private readonly DownloadApiScenario _download;
    private readonly string _root;
    private readonly bool _encrypted;
    private readonly int _chunkSize;

    private FileBackupScenario(DownloadApiScenario download, string root, byte[] zipBytes, byte[] raporBytes, byte[] bigBytes, bool encrypted, int chunkSize)
    {
        _download = download;
        _root = root;
        _encrypted = encrypted;
        ZipBytes = zipBytes;
        RaporBytes = raporBytes;
        BigBytes = bigBytes;
        TenantId = download.Backup.Backup.Setup.Tenant.Id;
        _chunkSize = chunkSize;
    }

    public BackupPlatform.Domain.Identity.TenantId TenantId { get; }
    public DownloadApiScenario Backup => _download;
    public AgentWorld World => _download.World;
    public BrowserSession Admin => _download.Admin;
    public BrowserSession PlatformAdmin { get; private set; } = null!;
    public BrowserSession OtherTenantAdmin { get; private set; } = null!;
    public string ArtifactPath => _download.ArtifactPath;
    public byte[] ZipBytes { get; }
    public byte[] RaporBytes { get; }
    public byte[] BigBytes { get; }
    public DownloadStoreFacade Store() => _download.Store();

    public static async Task<FileBackupScenario> CreateAsync(PostgreSqlFixture fixture, bool encrypted, int chunkSize,
        Action<IServiceCollection>? configureServices = null, bool kestrel = false)
    {
        var download = await DownloadApiScenario.CreateAsync(fixture, kestrel: kestrel, configureServices: configureServices);
        var root = Path.Combine(Path.GetTempPath(), "file-browse-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        var rapor = Encoding.UTF8.GetBytes("Rapor 2026 icerik");
        var special = Encoding.UTF8.GetBytes("Ozel rapor");
        var big = Enumerable.Range(0, 70_000).Select(i => (byte)((i * 37 + 11) % 251)).ToArray();
        await WriteAsync(Path.Combine(source, "Muhasebe", "rapor.txt"), rapor);
        await WriteAsync(Path.Combine(source, "Muhasebe", "rapor-ozel.txt"), special);
        await WriteAsync(Path.Combine(source, "Muhasebe", "Alt", "big.bin"), big);
        await WriteAsync(Path.Combine(source, "empty.txt"), []);
        await WriteAsync(Path.Combine(source, "root.txt"), rapor);
        var provider = new FileSystemBackupProvider([], null);
        var (_, staged) = await provider.CreateBackupAsync(new FileSystemBackupSource(source, [], []), staging, null, default);
        var zipBytes = await File.ReadAllBytesAsync(staged);
        var scenario = new FileBackupScenario(download, root, zipBytes, rapor, big, encrypted, chunkSize);
        await scenario.ReinstallAsync(zipBytes);
        var admin = await download.World.SeedUserAsync(platformAdmin: true);
        scenario.PlatformAdmin = await download.World.SignInAsync(admin);
        var otherUser = await download.World.SeedUserAsync();
        var otherTenant = await download.World.AddTenantAsync();
        await download.World.GrantAsync(otherTenant, otherUser);
        scenario.OtherTenantAdmin = await download.World.SignInAsync(otherUser);
        return scenario;
    }

    public Task<byte[]> ReinstallAsync(byte[] plain) =>
        _download.InstallArchiveAsync(plain, _encrypted, engine: DatabaseEngines.FileSystem, chunkSize: _chunkSize);

    public async Task SetReplicaUnavailableAsync(bool deletePending)
    {
        await using var context = _download.World.Database.CreatePlatformContext();
        var tenant = _download.Backup.Backup.Setup.Tenant.Id.Value;
        if (deletePending)
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE backup_replicas SET "Status" = 'DeletePending', "DeleteRequestedAt" = now() - interval '2 days',
                    "DeleteReason" = 'Manual', "DeleteAfter" = now() - interval '1 day'
                WHERE "TenantId" = {tenant} AND "ArtifactId" = {_download.Accepted.ArtifactId}
                """);
        }
        else
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE backup_replicas SET "Status" = 'Available', "VerificationState" = 'Unverified', "VerifiedAt" = NULL,
                    "DeleteRequestedAt" = NULL, "DeleteReason" = NULL, "DeleteAfter" = NULL
                WHERE "TenantId" = {tenant} AND "ArtifactId" = {_download.Accepted.ArtifactId}
                """);
        }
    }

    public async ValueTask DisposeAsync()
    {
        PlatformAdmin?.Client.Dispose();
        OtherTenantAdmin?.Client.Dispose();
        await _download.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    private static async Task WriteAsync(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, content);
    }
}
