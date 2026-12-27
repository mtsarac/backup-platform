using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.FileSystem;

namespace BackupPlatform.UnitTests.Backup;

public sealed class ReadyRestoreTargetTests
{
    [Fact]
    public async Task Alternate_restore_uses_the_agent_ready_folder_under_narrowed_file_roots()
    {
        var temp = Directory.CreateTempSubdirectory("bp-ready-restore-").FullName;
        var source = Path.Combine(temp, "source");
        var staging = Path.Combine(temp, "staging");
        var ready = Path.Combine(temp, "ready-restored");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(ready);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(source, "doc.txt"), "hello");
            var archives = new FileSystemBackupProvider([], null);
            var (_, archivePath) = await archives.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            var root = new Dictionary<string, FileSystemRoot> { ["files"] = new(source) };
            var engine = new FileSystemBackupEngine(root, archives, TimeProvider.System, readyRestoreDirectory: ready);
            var connection = new DatabaseConnectionSettings(new DatabaseEndpoint("localhost"));
            var inspection = await engine.InspectBackupAsync(connection, IntegratedDatabaseCredential.Instance,
                new RestoreInspectionRequest(new DatabaseServerPath(archivePath), false, agentFile: new AgentPath(archivePath)), default);
            var selection = new FileRestoreSelection(null, "@ready-restore");
            var precheck = await engine.PreCheckRestoreAsync(connection, IntegratedDatabaseCredential.Instance,
                new RestorePreCheckRequest("files", DatabaseRestoreMode.NewDatabase, false, 100) { Files = selection }, default);
            Assert.True(precheck.CanProceed, string.Join("; ", precheck.Items.Select(i => i.CheckId + ":" + i.Message)));
            var plan = await engine.PlanRestoreAsync(connection, IntegratedDatabaseCredential.Instance,
                new RestorePlanRequest("files", DatabaseRestoreMode.NewDatabase, false, inspection.Inspection!, selection), default);
            Assert.True(plan.Report.CanProceed, string.Join("; ", plan.Report.Items.Select(i => i.CheckId + ":" + i.Message)));
            var result = await engine.ExecuteRestoreAsync(connection, IntegratedDatabaseCredential.Instance,
                new DatabaseRestoreRequest("files", [new DatabaseRestoreStep(new DatabaseServerPath(archivePath), inspection.Inspection!, new AgentPath(archivePath))],
                    DatabaseRestoreMode.NewDatabase, false, plan.Plan!) { Files = selection }, null, default);
            Assert.True(result.Failure is null, result.Failure?.ReasonCode + ":" + result.Failure?.Message);
            Assert.Equal(DatabaseRestoreStatus.Succeeded, result.Status);
            Assert.Equal("hello", await File.ReadAllTextAsync(Path.Combine(ready, "doc.txt")));
            Assert.False(File.Exists(Path.Combine(source, "var", "lib", "backup-platform-agent", "restored", "doc.txt")));
        }
        finally { Directory.Delete(temp, true); }
    }

    [LinuxFact]
    public async Task Restore_precheck_failure_names_ready_folder_and_write_roots()
    {
        if (!OperatingSystem.IsLinux() || Environment.UserName == "root") return;
        var temp = Directory.CreateTempSubdirectory("bp-ready-hint-").FullName;
        var source = Path.Combine(temp, "source");
        var ready = Path.Combine(temp, "restored");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(ready);
        File.SetUnixFileMode(source, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(source) },
                archives, TimeProvider.System, readyRestoreDirectory: ready);
            var precheck = await engine.PreCheckRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestorePreCheckRequest("files", DatabaseRestoreMode.NewDatabase, false, 100)
                {
                    Files = new FileRestoreSelection(null, "")
                }, default);
            Assert.False(precheck.CanProceed);
            var item = Assert.Single(precheck.Items, entry => entry.CheckId == "file-system.target-writable");
            Assert.Contains(ready, item.Message);
            Assert.Contains("--write-roots", item.Message);
        }
        finally
        {
            File.SetUnixFileMode(source, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(temp, true);
        }
    }
}
