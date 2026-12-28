using BackupPlatform.Agent.Host;
using BackupPlatform.BackupProviders.FileSystem;
using BackupPlatform.Contracts.Files;
using Microsoft.Extensions.Configuration;

namespace BackupPlatform.AgentTests;

public sealed class AgentReadyFoldersTests
{
    [LinuxFact]
    public async Task Roots_report_the_ready_storage_folder_derived_from_the_instance_staging_path()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Agent:Backup:Staging:AgentDirectory"] = "/var/lib/backup-platform-agent-second/staging"
            }).Build();
        var folders = AgentReadyFolders.From(config);
        Assert.Equal("/var/lib/backup-platform-agent-second/storage", folders?.Storage);
        Assert.Equal("/var/lib/backup-platform-agent-second/restored", folders?.Restore);
        var browser = new FileSourceBrowser(new Dictionary<string, FileSystemRoot>
        {
            ["computer"] = FileBrowseDefaults.WholeComputer()["computer"]
        });
        var handler = new AgentFileBrowseHandler(browser, folders);
        var completion = await handler.HandleAsync(new FileBrowseTaskRequest
        {
            TaskId = Guid.NewGuid(), TenantId = Guid.NewGuid(), AgentId = Guid.NewGuid(), Kind = FileBrowseKinds.Roots
        }, default);
        Assert.True(completion.Succeeded);
        var root = Assert.Single(completion.Entries);
        Assert.Equal("/var/lib/backup-platform-agent-second/storage", root.ReadyStoragePath);
    }

    [LinuxFact]
    public void File_backup_precheck_requires_the_capability_for_the_installed_service_user()
    {
        Assert.True(FileSystemBackupEngine.HasBackupReadCapability("CapEff:\t0000000000000004\n"));
        Assert.False(FileSystemBackupEngine.HasBackupReadCapability("CapEff:\t0000000000200000\n"));
        Assert.False(FileSystemBackupEngine.HasBackupReadCapability("CapEff:\t0000000000000000\n"));
        var line = File.ReadLines("/proc/self/status").First(l => l.StartsWith("CapEff:", StringComparison.Ordinal));
        var expected = (Convert.ToUInt64(line["CapEff:".Length..].Trim(), 16) & (1UL << 2)) != 0;
        Assert.Equal(expected, FileSystemBackupEngine.HasBackupReadCapability());
    }
}
