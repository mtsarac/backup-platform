using System.Security.Cryptography;
using Renci.SshNet;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Sftp;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class SftpFolderListingIntegrationTests
{
    private static readonly string[] AllowedPrivateNetworks = ["127.0.0.1/32", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"];

    private static SftpStorageProvider CreateProvider(SftpServer server, string? remoteBaseDirectory) =>
        new(new SftpStorageOptions(server.Host, server.Port, server.User, "password",
                remoteBaseDirectory ?? string.Empty, server.Fingerprint, Guid.NewGuid(), Guid.NewGuid()),
            _ => ValueTask.FromResult(new SftpCredential(server.Password, null, null)),
            new SftpNetworkOptions(AllowedPrivateNetworks));

    [Theory]
    [MemberData(nameof(Servers))]
    public async Task Empty_base_directory_resolves_below_login_folder_and_never_to_root(bool chrooted, string expectedBase)
    {
        var server = chrooted ? TestContainers.SftpServer : TestContainers.SftpHomeServer;
        var provider = CreateProvider(server, null);
        var resolved = await provider.EnsureDefaultFolderAsync(CancellationToken.None);
        Assert.Equal(expectedBase, resolved);
        Assert.Equal(expectedBase, await provider.GetResolvedBaseDirectoryAsync(CancellationToken.None));

        var parent = expectedBase[..expectedBase.LastIndexOf('/')];
        var listing = await provider.ListFoldersAsync(parent, CancellationToken.None);
        Assert.Equal(expectedBase, listing.ResolvedBaseDirectory);
        Assert.Contains(listing.Entries, entry => entry.Path == expectedBase && entry.CanOpen);
        var rootListing = await provider.ListFoldersAsync("/", CancellationToken.None);
        Assert.Contains(rootListing.Entries, entry => entry.CanOpen);
    }

    [Fact]
    public async Task Listing_starts_at_root_and_marks_login_folder()
    {
        var provider = CreateProvider(TestContainers.SftpHomeServer, null);
        await provider.EnsureDefaultFolderAsync(CancellationToken.None);

        var listing = await provider.ListFoldersAsync("/", CancellationToken.None);
        Assert.Equal("/", listing.CurrentFolder);
        Assert.Contains(listing.Entries, entry => entry.Path == "/home" && entry.CanOpen);
        var homes = await provider.ListFoldersAsync("/home", CancellationToken.None);
        Assert.Contains(homes.Entries, entry => entry.Path == "/home/homeuser" && entry.CanOpen);
        Assert.DoesNotContain(listing.Entries, entry => entry.Name is "." or "..");
    }

    [Fact]
    public async Task Listing_is_capped_at_500_folders()
    {
        var server = TestContainers.SftpHomeServer;
        var provider = CreateProvider(server, null);
        await provider.EnsureDefaultFolderAsync(CancellationToken.None);
        using (var client = new SftpClient(server.Host, server.Port, server.User, server.Password))
        {
            client.HostKeyReceived += (_, e) => e.CanTrust = Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=') == server.Fingerprint["SHA256:".Length..];
            client.Connect();
            client.CreateDirectory("/home/homeuser/upload/many");
            for (var i = 1; i <= 505; i++) client.CreateDirectory($"/home/homeuser/upload/many/d{i}");
        }

        var listing = await provider.ListFoldersAsync("/home/homeuser/upload/many", CancellationToken.None);
        Assert.Equal(500, listing.Entries.Count);
        Assert.True(listing.Truncated);
    }

    [Fact]
    public async Task Create_folder_rejects_traversal_and_duplicates()
    {
        var provider = CreateProvider(TestContainers.SftpHomeServer, null);
        await provider.EnsureDefaultFolderAsync(CancellationToken.None);

        var created = await provider.CreateFolderAsync("/home/homeuser", "extra-folder", CancellationToken.None);
        Assert.Equal("/home/homeuser/extra-folder", created.Path);
        await Assert.ThrowsAsync<StorageException>(() => provider.CreateFolderAsync("/home/homeuser", "extra-folder", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => provider.CreateFolderAsync("/home/homeuser", "../escape", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => provider.CreateFolderAsync("/home/homeuser", "nested/folder", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => provider.CreateFolderAsync("/home/homeuser", "folder/", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => provider.CreateFolderAsync("/home/homeuser", ".", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => provider.CreateFolderAsync("/home/homeuser", "..", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => provider.CreateFolderAsync("/home/homeuser", "", CancellationToken.None));
    }

    [Fact]
    public async Task Backup_to_selected_folder_with_spaces_and_turkish_letters()
    {
        var server = TestContainers.SftpHomeServer;
        var browser = CreateProvider(server, null);
        var parent = await browser.CreateFolderAsync("/home/homeuser", $"backup-{Guid.NewGuid():N}", CancellationToken.None);
        var folder = await browser.CreateFolderAsync(parent.Path, "Yedekler 2026", CancellationToken.None);
        var named = await browser.CreateFolderAsync(parent.Path, " İş arşivi.\\ ", CancellationToken.None);
        Assert.Equal(parent.Path + "/ İş arşivi.\\ ", named.Path);
        var listing = await browser.ListFoldersAsync(parent.Path, CancellationToken.None);
        Assert.Contains(listing.Entries, entry => entry.Path == named.Path);
        Assert.Equal(named.Path, (await browser.ListFoldersAsync(named.Path, CancellationToken.None)).CurrentFolder);
        await AssertBackupLandsBelow(server, folder.Path);
        await AssertBackupLandsBelow(server, named.Path);
    }

    private static async Task AssertBackupLandsBelow(SftpServer server, string folderPath)
    {
        var tenantId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var options = new SftpStorageOptions(server.Host, server.Port, server.User, "password", folderPath,
            server.Fingerprint, tenantId, connectionId);
        var provider = new SftpStorageProvider(options,
            _ => ValueTask.FromResult(new SftpCredential(server.Password, null, null)),
            new SftpNetworkOptions(AllowedPrivateNetworks));
        var key = new StorageObjectKey($"{tenantId:N}/job/run/attempt/backup.bak");
        using var content = new MemoryStream([1, 2, 3]);
        await provider.PutAsync(key, content, new StoragePutOptions(StorageOverwritePolicy.Fail, null, 3), null, CancellationToken.None);
        Assert.True(await provider.ExistsAsync(key, CancellationToken.None));
        Assert.StartsWith(folderPath + "/tenants/", new SftpPathResolver(options).ResolveCheckedRemotePath(key));
    }

    public static TheoryData<bool, string> Servers => new()
    {
        { true, "/upload/backup-platform" },
        { false, "/home/homeuser/backup-platform" }
    };
}
