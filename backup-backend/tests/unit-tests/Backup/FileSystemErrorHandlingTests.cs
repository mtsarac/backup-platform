using BackupPlatform.Agent.Core.Backup;
using BackupPlatform.Agent.Core.Restore;
using BackupPlatform.Agent.Core.Tasks;
using BackupPlatform.Application.Backups;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.FileSystem;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BackupPlatform.UnitTests.Backup;

public sealed class FileSystemErrorHandlingTests
{
    [Fact]
    public void FailureOf_maps_file_access_locked_and_generic_io_never_to_staging_invalid()
    {
        Assert.Equal(("file-access-denied", BackupFailureCause.FileAccessDenied),
            FileSystemBackupEngine.FailureOf(new FileAccessFailureException(FileFailureKind.AccessDenied, "secret/a.txt", "denied")));
        Assert.Equal(("file-access-denied", BackupFailureCause.FileAccessDenied),
            FileSystemBackupEngine.FailureOf(new UnauthorizedAccessException("denied")));
        Assert.Equal(("file-access-denied", BackupFailureCause.FileAccessDenied),
            FileSystemBackupEngine.FailureOf(new IOException("rofs", 30)));
        Assert.Equal(("file-locked", BackupFailureCause.FileLocked),
            FileSystemBackupEngine.FailureOf(new FileAccessFailureException(FileFailureKind.Locked, "db/lock", "locked")));
        Assert.Equal(("file-locked", BackupFailureCause.FileLocked),
            FileSystemBackupEngine.FailureOf(new IOException("sharing", unchecked((int)0x80070020))));
        Assert.Equal(("file-backup-failed", BackupFailureCause.FileBackupFailed),
            FileSystemBackupEngine.FailureOf(new IOException("generic")));
    }

    [LinuxFact]
    public async Task Unreadable_file_during_backup_reports_FileAccessDenied_and_relative_FailureDetail()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        using var harness = new PipelineHarness();
        var source = Path.Combine(Path.GetTempPath(), "bp-unreadable-file-" + Guid.NewGuid().ToString("N"));
        var sub = Path.Combine(source, "private");
        Directory.CreateDirectory(sub);
        var secret = Path.Combine(sub, "key.pem");
        await File.WriteAllTextAsync(secret, "secret");
        File.SetUnixFileMode(secret, UnixFileMode.None);
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(source) }, archives, TimeProvider.System);
            var request = new FullBackupRequest("files", harness.Staging, "backup.zip", new FullBackupOptions
            {
                Files = new FileBackupSelection([], ["**"], [], "Skip")
            });
            var result = await engine.ExecuteFullBackupAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance, request, null, default);
            Assert.Equal(FullBackupStatus.Failed, result.Status);
            Assert.Equal(BackupFailureCause.FileAccessDenied, result.Failure!.Cause);
            Assert.Equal("file-access-denied", result.Failure.ReasonCode);
            Assert.Equal("private/key.pem", result.Failure.FailureDetail);
        }
        finally
        {
            File.SetUnixFileMode(secret, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Directory.Delete(source, recursive: true);
        }
    }

    [LinuxFact]
    public async Task Unreadable_subfolder_during_precheck_reports_FileAccessDenied_and_relative_FailureDetail()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        using var harness = new PipelineHarness();
        var source = Path.Combine(Path.GetTempPath(), "bp-unreadable-dir-" + Guid.NewGuid().ToString("N"));
        var lockedDir = Path.Combine(source, "restricted");
        Directory.CreateDirectory(lockedDir);
        await File.WriteAllTextAsync(Path.Combine(lockedDir, "a.txt"), "data");
        File.SetUnixFileMode(lockedDir, UnixFileMode.None);
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(source) }, archives, TimeProvider.System);
            var pipeline = new DatabaseBackupPipeline([engine], [harness.Storage], new PassThroughArtifactPreparer(), NullLogger<DatabaseBackupPipeline>.Instance);
            var request = new DatabaseBackupPipelineRequest(engine.Engine, new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                "files", harness.Staging, StorageProviderId.Local, new StorageObjectKey("files"),
                new FullBackupOptions { Files = new FileBackupSelection([], ["**"], [], "Skip") });
            var result = await pipeline.RunFullBackupAsync(request, null, default);
            Assert.Equal(DatabaseBackupStatus.Failed, result.Status);
            Assert.Equal(BackupFailureCause.FileAccessDenied, result.Failure!.Cause);
            Assert.Equal("file-access-denied", result.Failure.ReasonCode);
            Assert.Equal("restricted", result.Failure.FailureDetail);
        }
        finally
        {
            File.SetUnixFileMode(lockedDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(source, recursive: true);
        }
    }

    [Fact]
    public async Task Restore_target_exists_without_overwrite_reports_FileTargetExists_and_never_SqlRestoreFailed()
    {
        var temp = Path.Combine(Path.GetTempPath(), "bp-restore-exists-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(temp, "source");
        var staging = Path.Combine(temp, "staging");
        var target = Path.Combine(temp, "target");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(target);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(source, "doc.txt"), "new");
            await File.WriteAllTextAsync(Path.Combine(target, "doc.txt"), "existing");
            var archives = new FileSystemBackupProvider([], null);
            var (_, archivePath) = await archives.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(target) }, archives, TimeProvider.System);
            var inspection = await engine.InspectBackupAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestoreInspectionRequest(new DatabaseServerPath(archivePath), false, agentFile: new AgentPath(archivePath)), default);
            var plan = await engine.PlanRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestorePlanRequest("files", DatabaseRestoreMode.NewDatabase, false, inspection.Inspection!), default);
            var result = await engine.ExecuteRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new DatabaseRestoreRequest("files", [new DatabaseRestoreStep(new DatabaseServerPath(archivePath), inspection.Inspection!, new AgentPath(archivePath))],
                    DatabaseRestoreMode.NewDatabase, false, plan.Plan!), null, default);

            Assert.Equal(DatabaseRestoreStatus.Failed, result.Status);
            Assert.Equal(RestoreFailureKind.FileRestoreFailed, result.Failure!.Kind);
            Assert.Equal(RestoreReasonCodes.FileTargetExists, result.Failure.ReasonCode);
            Assert.Equal(RestoreAgentFailureCodes.FileTargetExists,
                RestoreFailureMapping.Map(result.Failure.ReasonCode, result.Failure.Cause, result.Failure.Kind));
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [Fact]
    public async Task Restore_precheck_passes_on_writable_original_and_alternate_targets_and_cleans_up_probe()
    {
        var temp = Path.Combine(Path.GetTempPath(), "bp-restore-probe-" + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(temp, "target");
        Directory.CreateDirectory(target);
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(target) }, archives, TimeProvider.System);

            var original = await engine.PreCheckRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestorePreCheckRequest("files", DatabaseRestoreMode.ReplaceExistingDatabase, false, 100), default);
            Assert.True(original.CanProceed);
            Assert.Contains(original.Items, item => item.CheckId == "file-system.target-writable" && item.Status == BackupPreCheckStatus.Passed);
            Assert.Empty(Directory.GetFileSystemEntries(target));

            var alternate = await engine.PreCheckRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestorePreCheckRequest("files", DatabaseRestoreMode.NewDatabase, false, 100) { Files = new FileRestoreSelection(null, "restored/sub") }, default);
            Assert.True(alternate.CanProceed);
            Assert.Contains(alternate.Items, item => item.CheckId == "file-system.target-writable" && item.Status == BackupPreCheckStatus.Passed);
            Assert.Empty(Directory.GetFileSystemEntries(target));
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [LinuxFact]
    public async Task Restore_precheck_fails_with_file_target_not_writable_on_readonly_target()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var temp = Path.Combine(Path.GetTempPath(), "bp-restore-ro-" + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(temp, "target");
        Directory.CreateDirectory(target);
        File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(target) }, archives, TimeProvider.System);
            var report = await engine.PreCheckRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestorePreCheckRequest("files", DatabaseRestoreMode.ReplaceExistingDatabase, false, 100), default);
            Assert.False(report.CanProceed);
            var item = Assert.Single(report.Items, entry => entry.CheckId == "file-system.target-writable");
            Assert.Equal(BackupPreCheckStatus.Failed, item.Status);
            Assert.Equal(RestoreReasonCodes.FileTargetNotWritable, item.ReasonCode);
            Assert.Equal(RestoreAgentFailureCodes.FileTargetNotWritable, RestoreFailureMapping.FromReason(item.ReasonCode));
        }
        finally
        {
            File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void RestoreFailureMapping_maps_all_file_restore_reason_codes_and_kind()
    {
        Assert.Equal(RestoreAgentFailureCodes.FileTargetNotWritable, RestoreFailureMapping.Map(RestoreReasonCodes.FileTargetNotWritable, BackupFailureCause.Unclassified, RestoreFailureKind.FileRestoreFailed));
        Assert.Equal(RestoreAgentFailureCodes.FileLocked, RestoreFailureMapping.Map(RestoreReasonCodes.FileLocked, BackupFailureCause.Unclassified, RestoreFailureKind.FileRestoreFailed));
        Assert.Equal(RestoreAgentFailureCodes.FileDiskFull, RestoreFailureMapping.Map(RestoreReasonCodes.FileDiskFull, BackupFailureCause.Unclassified, RestoreFailureKind.FileRestoreFailed));
        Assert.Equal(RestoreAgentFailureCodes.FileTargetExists, RestoreFailureMapping.Map(RestoreReasonCodes.FileTargetExists, BackupFailureCause.Unclassified, RestoreFailureKind.FileRestoreFailed));
        Assert.Equal(RestoreAgentFailureCodes.FileRestoreFailed, RestoreFailureMapping.Map(RestoreReasonCodes.FileRestoreFailed, BackupFailureCause.Unclassified, RestoreFailureKind.FileRestoreFailed));
        Assert.Equal(RestoreAgentFailureCodes.FileRestoreFailed, RestoreFailureMapping.Map("unknown", BackupFailureCause.Unclassified, RestoreFailureKind.FileRestoreFailed));
    }

    [Theory]
    [InlineData("private/key.pem", true)]
    [InlineData(null, true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("C:/secret.txt", false)]
    [InlineData("/absolute/path", false)]
    [InlineData("\\windows\\path", false)]
    [InlineData("a/../b", false)]
    [InlineData("bad\nchar", false)]
    public void BackupInputValidation_validates_FailureDetail(string? detail, bool expected)
    {
        var config = new BackupConfiguration("file-system", "files", "localhost", null, true, null, true, false, "default", "", true, "Preferred", "Preferred")
        {
            Destinations = [new BackupDestination("local", null, true)],
            Files = new FileBackupPolicy()
        };
        var request = new BackupTaskCompletionRequest
        {
            LeaseToken = Guid.NewGuid(),
            Status = "Failed",
            FailureCode = BackupFailureCodes.FileAccessDenied,
            FailureDetail = detail
        };
        Assert.Equal(expected, BackupInputValidation.IsValidCompletion(request, config, BackupTypes.Full));
    }

    [Fact]
    public void BackupOrchestrator_ToView_exposes_FailureDetail_on_attempt_and_run()
    {
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var config = new BackupConfiguration("file-system", "files", "localhost", null, true, null, true, false, "default", "", true, "Preferred", "Preferred")
        {
            Destinations = [new BackupDestination("local", null, true)],
            Files = new FileBackupPolicy()
        };
        var run = new BackupRun(Guid.NewGuid(), TenantId.New(), Guid.NewGuid(), AgentId.New(), config, "key", now);
        run.QueueFirstAttempt(Guid.NewGuid(), now);
        var token = Guid.NewGuid();
        run.Claim(token, now, TimeSpan.FromMinutes(2));
        run.Start(token, now, "1.0", "1.0", "Linux");
        run.Complete(token, now.AddSeconds(5), new Domain.Backups.BackupCompletion(BackupStatus.Failed, BackupFailureCodes.FileAccessDenied, null, FailureDetail: "private/key.pem"));

        var view = BackupOrchestrator.ToView(run, null);
        Assert.Equal("private/key.pem", view.FailureDetail);
        Assert.Equal("private/key.pem", Assert.Single(view.Attempts).FailureDetail);
    }

    [Fact]
    public async Task Restore_precheck_fails_with_file_target_exists_when_alternate_segment_is_a_file()
    {
        var temp = Path.Combine(Path.GetTempPath(), "bp-restore-conflict-" + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(temp, "target");
        Directory.CreateDirectory(target);
        await File.WriteAllTextAsync(Path.Combine(target, "restored"), "not a dir");
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(target) }, archives, TimeProvider.System);
            var report = await engine.PreCheckRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestorePreCheckRequest("files", DatabaseRestoreMode.NewDatabase, false, 100) { Files = new FileRestoreSelection(null, "restored/sub") }, default);
            Assert.False(report.CanProceed);
            var item = Assert.Single(report.Items, entry => entry.CheckId == "file-system.target-writable");
            Assert.Equal(BackupPreCheckStatus.Failed, item.Status);
            Assert.Equal(RestoreReasonCodes.FileTargetExists, item.ReasonCode);
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [LinuxFact]
    public async Task Backup_precheck_fails_with_FileAccessDenied_on_unreadable_root()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        using var harness = new PipelineHarness();
        var temp = Path.Combine(Path.GetTempPath(), "bp-backup-root-denied-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(temp, "source");
        Directory.CreateDirectory(source);
        File.SetUnixFileMode(source, UnixFileMode.None);
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(source) }, archives, TimeProvider.System);
            var report = await engine.PreCheckFullBackupAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new FullBackupPreCheckRequest("files", [], harness.Staging)
                {
                    Files = new FileBackupSelection([], ["**"], [], "Skip")
                }, default);
            Assert.False(report.CanProceed);
            var item = Assert.Single(report.Items, entry => entry.CheckId == "file-system.source");
            Assert.Equal(BackupPreCheckStatus.Failed, item.Status);
            Assert.Equal("file-access-denied", item.ReasonCode);
            Assert.Equal(BackupFailureCause.FileAccessDenied, item.Cause);
        }
        finally
        {
            File.SetUnixFileMode(source, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(temp, recursive: true);
        }
    }

    [LinuxFact]
    public async Task Restore_precheck_fails_with_file_target_not_writable_on_unreadable_root()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var temp = Path.Combine(Path.GetTempPath(), "bp-restore-root-denied-" + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(temp, "target");
        Directory.CreateDirectory(target);
        File.SetUnixFileMode(target, UnixFileMode.None);
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(target) }, archives, TimeProvider.System);
            var report = await engine.PreCheckRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestorePreCheckRequest("files", DatabaseRestoreMode.ReplaceExistingDatabase, false, 100), default);
            Assert.False(report.CanProceed);
            var item = Assert.Single(report.Items, entry => entry.CheckId == "file-system.source");
            Assert.Equal(BackupPreCheckStatus.Failed, item.Status);
            Assert.Equal(RestoreReasonCodes.FileTargetNotWritable, item.ReasonCode);
            Assert.NotEqual(BackupFailureCause.InvalidConfiguration, item.Cause);
            Assert.Equal(RestoreAgentFailureCodes.FileTargetNotWritable, RestoreFailureMapping.FromReason(item.ReasonCode));
        }
        finally
        {
            File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(temp, recursive: true);
        }
    }
}
