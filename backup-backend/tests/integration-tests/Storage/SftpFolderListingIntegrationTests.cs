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
    }

    public static TheoryData<bool, string> Servers => new()
    {
        { true, "/upload/backup-platform" },
        { false, "/home/homeuser/backup-platform" }
    };
}
