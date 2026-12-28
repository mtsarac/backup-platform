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
using BackupPlatform.UnitTests.RestorePipeline;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BackupPlatform.UnitTests.Backup;

public sealed class FileSystemErrorHandlingTests
{
    [Fact]
    public void FailureOf_separates_source_file_failures_from_staging_failures()
    {
        Assert.Equal(("file-access-denied", BackupFailureCause.FileAccessDenied),
            FileSystemBackupEngine.FailureOf(new FileAccessFailureException(FileFailureKind.AccessDenied, "secret/a.txt", "denied")));
        Assert.Equal(("file-locked", BackupFailureCause.FileLocked),
            FileSystemBackupEngine.FailureOf(new FileAccessFailureException(FileFailureKind.Locked, "db/lock", "locked")));
        Assert.Equal(("staging-disk-full", BackupFailureCause.StagingDiskFull),
            FileSystemBackupEngine.FailureOf(new FileAccessFailureException(FileFailureKind.DiskFull, null, "full")));
        Assert.Equal(("file-backup-failed", BackupFailureCause.FileBackupFailed),
            FileSystemBackupEngine.FailureOf(new FileAccessFailureException(FileFailureKind.Other, "a.txt", "other")));
        Assert.Equal(("staging-disk-full", BackupFailureCause.StagingDiskFull),
            FileSystemBackupEngine.FailureOf(new IOException("enospc", 28)));
        Assert.Equal(("file-backup-failed", BackupFailureCause.StagingInvalid),
            FileSystemBackupEngine.FailureOf(new UnauthorizedAccessException("denied")));
        Assert.Equal(("file-backup-failed", BackupFailureCause.StagingInvalid),
            FileSystemBackupEngine.FailureOf(new IOException("generic")));
    }

    [LinuxFact]
    public async Task An_unreadable_file_is_left_out_and_the_backup_succeeds_with_skipped_detail()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        using var harness = new PipelineHarness();
        var source = Path.Combine(Path.GetTempPath(), "bp-unreadable-file-" + Guid.NewGuid().ToString("N"));
        var sub = Path.Combine(source, "private");
        Directory.CreateDirectory(sub);
        var secret = Path.Combine(sub, "key.pem");
        await File.WriteAllTextAsync(secret, "secret");
        await File.WriteAllTextAsync(Path.Combine(source, "ok1.txt"), "ok");
        await File.WriteAllTextAsync(Path.Combine(source, "ok2.txt"), "ok");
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
            Assert.Equal(FullBackupStatus.Succeeded, result.Status);
            var manifest = await archives.InspectAsync(result.StagedFile!.AgentPath.Value, default);
            Assert.Equal(["ok1.txt", "ok2.txt"], manifest.Files.Where(entry => !entry.IsDirectory).Select(entry => entry.RelativePath).Order().ToArray());
            Assert.Equal(("private/key.pem", "AccessDenied"), Assert.Single(manifest.Skipped ?? []) is { } skipped ? (skipped.RelativePath, skipped.Reason) : default);
        }
        finally
        {
            File.SetUnixFileMode(secret, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Directory.Delete(source, recursive: true);
        }
    }

    [LinuxFact]
    public async Task An_unreadable_subfolder_is_left_out_as_one_line_and_the_backup_succeeds()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        using var harness = new PipelineHarness();
        var source = Path.Combine(Path.GetTempPath(), "bp-unreadable-dir-" + Guid.NewGuid().ToString("N"));
        var lockedDir = Path.Combine(source, "restricted");
        Directory.CreateDirectory(lockedDir);
        await File.WriteAllTextAsync(Path.Combine(lockedDir, "a.txt"), "data");
        await File.WriteAllTextAsync(Path.Combine(source, "ok1.txt"), "ok");
        await File.WriteAllTextAsync(Path.Combine(source, "ok2.txt"), "ok");
        File.SetUnixFileMode(lockedDir, UnixFileMode.None);
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(source) }, archives, TimeProvider.System);
            var request = new FullBackupRequest("files", harness.Staging, "backup.zip", new FullBackupOptions
            {
                Files = new FileBackupSelection([], ["**"], [], "Skip")
            });
            var result = await engine.ExecuteFullBackupAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance, request, null, default);
            Assert.Equal(FullBackupStatus.Succeeded, result.Status);
            var manifest = await archives.InspectAsync(result.StagedFile!.AgentPath.Value, default);
            Assert.Equal(["ok1.txt", "ok2.txt"], manifest.Files.Where(entry => !entry.IsDirectory).Select(entry => entry.RelativePath).Order().ToArray());
            Assert.Equal(("restricted", "FolderAccessDenied"), Assert.Single(manifest.Skipped ?? []) is { } skipped ? (skipped.RelativePath, skipped.Reason) : default);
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
    [InlineData("docs/\u202Etxt.exe", false)]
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

    [LinuxFact]
    public async Task Locked_file_is_left_out_with_Locked_reason_and_the_backup_succeeds()
    {
        if (OperatingSystem.IsWindows()) return;
        using var harness = new PipelineHarness();
        var source = Path.Combine(Path.GetTempPath(), "bp-locked-file-" + Guid.NewGuid().ToString("N"));
        var sub = Path.Combine(source, "locked");
        Directory.CreateDirectory(sub);
        var file = Path.Combine(sub, "data.bin");
        await File.WriteAllBytesAsync(file, [1, 2, 3, 4]);
        await File.WriteAllTextAsync(Path.Combine(source, "ok1.txt"), "ok");
        await File.WriteAllTextAsync(Path.Combine(source, "ok2.txt"), "ok");
        try
        {
            using var holder = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var archives = new FileSystemBackupProvider([], null);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(source) }, archives, TimeProvider.System);
            var request = new FullBackupRequest("files", harness.Staging, "backup.zip", new FullBackupOptions
            {
                Files = new FileBackupSelection([], ["**"], [], "Skip")
            });
            var result = await engine.ExecuteFullBackupAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance, request, null, default);
            Assert.Equal(FullBackupStatus.Succeeded, result.Status);
            var manifest = await archives.InspectAsync(result.StagedFile!.AgentPath.Value, default);
            Assert.Equal(["ok1.txt", "ok2.txt"], manifest.Files.Where(entry => !entry.IsDirectory).Select(entry => entry.RelativePath).Order().ToArray());
            Assert.Equal(("locked/data.bin", "Locked"), Assert.Single(manifest.Skipped ?? []) is { } skipped ? (skipped.RelativePath, skipped.Reason) : default);
        }
        finally
        {
            Directory.Delete(source, recursive: true);
        }
    }

    [LinuxFact]
    public async Task Selected_path_below_unreadable_folder_reports_FileAccessDenied_with_selected_FailureDetail()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        using var harness = new PipelineHarness();
        var source = Path.Combine(Path.GetTempPath(), "bp-selected-denied-" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(source, "d");
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "f"), "secret");
        File.SetUnixFileMode(dir, UnixFileMode.None);
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(source) }, archives, TimeProvider.System);
            var precheck = await engine.PreCheckFullBackupAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new FullBackupPreCheckRequest("files", [], harness.Staging)
                {
                    Files = new FileBackupSelection(["d/f"], ["**"], [], "Skip")
                }, default);
            Assert.False(precheck.CanProceed);
            var item = Assert.Single(precheck.Items, entry => entry.Status == BackupPreCheckStatus.Failed);
            Assert.Equal(BackupFailureCause.FileAccessDenied, item.Cause);
            Assert.Equal("d/f", item.FailureDetail);

            var result = await engine.ExecuteFullBackupAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new FullBackupRequest("files", harness.Staging, "backup.zip", new FullBackupOptions
                {
                    Files = new FileBackupSelection(["d/f"], ["**"], [], "Skip")
                }), null, default);
            Assert.Equal(FullBackupStatus.Failed, result.Status);
            Assert.Equal(BackupFailureCause.FileAccessDenied, result.Failure!.Cause);
            Assert.Equal("d/f", result.Failure.FailureDetail);
        }
        finally
        {
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(source, recursive: true);
        }
    }

    [LinuxFact]
    public async Task PlanRestoreAsync_fails_with_file_target_not_writable_when_existing_target_subfolder_is_readonly()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var temp = Path.Combine(Path.GetTempPath(), "bp-plan-ro-sub-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(temp, "source");
        var staging = Path.Combine(temp, "staging");
        var target = Path.Combine(temp, "target");
        Directory.CreateDirectory(Path.Combine(source, "sub"));
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(Path.Combine(target, "sub"));
        await File.WriteAllTextAsync(Path.Combine(source, "sub", "doc.txt"), "data");
        File.SetUnixFileMode(Path.Combine(target, "sub"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var (_, archivePath) = await archives.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(target) }, archives, TimeProvider.System);
            var inspection = await engine.InspectBackupAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestoreInspectionRequest(new DatabaseServerPath(archivePath), false, agentFile: new AgentPath(archivePath)), default);
            var plan = await engine.PlanRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestorePlanRequest("files", DatabaseRestoreMode.ReplaceExistingDatabase, false, inspection.Inspection!), default);

            Assert.False(plan.Report.CanProceed);
            var item = Assert.Single(plan.Report.Items, entry => entry.CheckId == "file-system.target-writable");
            Assert.Equal(BackupPreCheckStatus.Failed, item.Status);
            Assert.Equal(RestoreReasonCodes.FileTargetNotWritable, item.ReasonCode);
        }
        finally
        {
            File.SetUnixFileMode(Path.Combine(target, "sub"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(temp, recursive: true);
        }
    }

    [LinuxFact]
    public void CheckRestoreTargetFoldersWritable_stops_at_max_folders_cap()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var temp = Path.Combine(Path.GetTempPath(), "bp-folder-cap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var dirs = new List<string>(1005);
        for (var i = 0; i < 1005; i++)
        {
            var name = $"d-{i:D4}";
            Directory.CreateDirectory(Path.Combine(temp, name));
            dirs.Add(name);
        }
        var last = Path.Combine(temp, "d-1004");
        File.SetUnixFileMode(last, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            archives.CheckRestoreTargetFoldersWritable(temp, "", dirs, maxFolders: 1000);
            var ex = Assert.Throws<FileAccessFailureException>(() => archives.CheckRestoreTargetFoldersWritable(temp, "", dirs, maxFolders: 1005));
            Assert.Equal(FileFailureKind.AccessDenied, ex.Kind);
        }
        finally
        {
            File.SetUnixFileMode(last, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void CheckTargetWritable_probes_both_file_and_directory_and_leaves_no_leftovers()
    {
        var temp = Path.Combine(Path.GetTempPath(), "bp-probe-clean-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            archives.CheckTargetWritable(temp);
            Assert.Empty(Directory.GetFileSystemEntries(temp));
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Theory]
    [InlineData(BackupFailureCodes.FileAccessDenied, true)]
    [InlineData(BackupFailureCodes.FileLocked, true)]
    [InlineData(BackupFailureCodes.FileBackupFailed, true)]
    [InlineData(BackupFailureCodes.SqlBackupFailed, false)]
    [InlineData(BackupFailureCodes.StagingDiskFull, false)]
    public void BackupInputValidation_rejects_FailureDetail_on_non_file_failure_codes(string failureCode, bool expected)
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
            FailureCode = failureCode,
            FailureDetail = "sub/file.txt"
        };
        Assert.Equal(expected, BackupInputValidation.IsValidCompletion(request, config, BackupTypes.Full));
    }

    [Fact]
    public void BackupInputValidation_rejects_SkippedFiles_on_other_engines_and_unsafe_entries()
    {
        var fileConfig = new BackupConfiguration("file-system", "files", "localhost", null, true, null, true, false, "default", "", true, "Preferred", "Preferred")
        {
            Destinations = [new BackupDestination("local", null, true)],
            Files = new FileBackupPolicy()
        };
        var postgresConfig = fileConfig with { Engine = "postgres", Files = null };
        var request = new BackupTaskCompletionRequest
        {
            LeaseToken = Guid.NewGuid(),
            Status = "Failed",
            FailureCode = BackupFailureCodes.FileAccessDenied,
            SkippedFiles = new(1, [new("docs/a.txt", "AccessDenied")])
        };
        Assert.False(BackupInputValidation.IsValidCompletion(request, fileConfig, BackupTypes.Full));
        Assert.False(BackupInputValidation.IsValidCompletion(request with { Status = "Succeeded", FailureCode = null }, postgresConfig, BackupTypes.Full));
        Assert.False(BackupInputValidation.ValidSkippedEntry(new("../escape.txt", "AccessDenied"), "linux"));
        Assert.True(BackupInputValidation.ValidSkippedEntry(new("docs/\u202Ea.txt", "AccessDenied"), "linux"));
        Assert.False(BackupInputValidation.ValidSkippedEntry(new("docs/a.txt", "Unexpected"), "linux"));
    }

    [Theory]
    [InlineData(BackupFailureCause.FileAccessDenied, nameof(BackupTaskFailureCode.FileAccessDenied), "private/key.pem")]
    [InlineData(BackupFailureCause.FileLocked, nameof(BackupTaskFailureCode.FileLocked), "db/lock.bin")]
    [InlineData(BackupFailureCause.FileBackupFailed, nameof(BackupTaskFailureCode.FileBackupFailed), "docs/corrupt.txt")]
    [InlineData(BackupFailureCause.StagingDiskFull, nameof(BackupTaskFailureCode.StagingDiskFull), null)]
    public void BackupTaskResultMapper_maps_file_and_staging_disk_full_causes_and_preserves_FailureDetail(
        BackupFailureCause cause, string expectedCode, string? detail)
    {
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var task = new BackupTaskSnapshot
        {
            RunId = Guid.NewGuid(),
            JobId = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            AttemptId = Guid.NewGuid(),
            AttemptNumber = 1,
            LeaseToken = Guid.NewGuid(),
            LeaseExpiresAt = now.AddMinutes(2),
            Configuration = new BackupExecutionConfiguration { Engine = "file-system", Database = "files" }
        };
        var failure = new BackupFailure(BackupFailureKind.VerificationFailed, BackupExecutionStage.BackingUp, "reason", "failed", cause)
        {
            FailureDetail = detail
        };
        var pipelineResult = new DatabaseBackupPipelineResult
        {
            Status = DatabaseBackupStatus.Failed,
            FinalStage = BackupExecutionStage.BackingUp,
            Failure = failure,
            StartedAt = now,
            FinishedAt = now,
            BackupStartedAt = now
        };

        var mapped = BackupTaskResultMapper.Map(task, pipelineResult);

        Assert.Equal("Failed", mapped.Status);
        Assert.Equal(expectedCode, mapped.FailureCode);
        Assert.Equal(detail, mapped.FailureDetail);
    }

    [Fact]
    public async Task DatabaseBackupExecution_propagates_FailureDetail_from_precheck_item()
    {
        using var harness = new PipelineHarness();
        var provider = new PreCheckFailingProvider("file-access-denied", BackupFailureCause.FileAccessDenied, "secret/report.pdf");
        var pipeline = new DatabaseBackupPipeline([provider], [harness.Storage], new PassThroughArtifactPreparer(), NullLogger<DatabaseBackupPipeline>.Instance);
        var request = new DatabaseBackupPipelineRequest(provider.Engine, new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
            "files", harness.Staging, StorageProviderId.Local, new StorageObjectKey("files"), FullBackupOptions.None);

        var result = await pipeline.RunFullBackupAsync(request, null, default);

        Assert.Equal(DatabaseBackupStatus.Failed, result.Status);
        Assert.Equal(BackupFailureCause.FileAccessDenied, result.Failure!.Cause);
        Assert.Equal("secret/report.pdf", result.Failure.FailureDetail);
    }

    [Fact]
    public async Task DatabaseRestorePreparation_forwards_Files_to_PreCheckRestoreAsync_and_PlanRestoreAsync()
    {
        using var harness = new RestorePipelineHarness();
        var files = new FileRestoreSelection(["docs/a.txt"], "alternate/dir");
        var request = harness.Request() with { Files = files };

        var result = await harness.RunAsync(request);

        Assert.Equal(DatabaseRestoreStatus.Succeeded, result.Status);
        Assert.Equal(files, Assert.Single(harness.Provider.PreChecks).Files);
        Assert.Equal(files, Assert.Single(harness.Provider.Plans).Files);
    }

    [Theory]
    [InlineData(typeof(UnauthorizedAccessException), 0, RestoreReasonCodes.FileTargetNotWritable, RestoreAgentFailureCodes.FileTargetNotWritable)]
    [InlineData(typeof(IOException), unchecked((int)0x80070020), RestoreReasonCodes.FileLocked, RestoreAgentFailureCodes.FileLocked)]
    [InlineData(typeof(IOException), 28, RestoreReasonCodes.FileDiskFull, RestoreAgentFailureCodes.FileDiskFull)]
    [InlineData(typeof(IOException), 0, RestoreReasonCodes.FileRestoreFailed, RestoreAgentFailureCodes.FileRestoreFailed)]
    public async Task ExecuteRestoreAsync_maps_all_file_restore_failure_outcomes(
        Type exceptionType, int hresult, string expectedReason, string expectedAgentCode)
    {
        var temp = Path.Combine(Path.GetTempPath(), "bp-restore-err-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(temp, "source");
        var staging = Path.Combine(temp, "staging");
        var target = Path.Combine(temp, "target");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(target);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(source, "doc.txt"), "payload");
            var archives = new FileSystemBackupProvider([], null);
            var (_, archivePath) = await archives.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(target) }, archives, TimeProvider.System);
            var inspection = await engine.InspectBackupAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestoreInspectionRequest(new DatabaseServerPath(archivePath), false, agentFile: new AgentPath(archivePath)), default);
            var plan = await engine.PlanRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestorePlanRequest("files", DatabaseRestoreMode.ReplaceExistingDatabase, false, inspection.Inspection!), default);
            Exception thrown = exceptionType == typeof(UnauthorizedAccessException)
                ? new UnauthorizedAccessException("denied")
                : hresult == 0 ? new IOException("io") : new IOException("io", hresult);

            var result = await engine.ExecuteRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new DatabaseRestoreRequest("files", [new DatabaseRestoreStep(new DatabaseServerPath(archivePath), inspection.Inspection!, new AgentPath(archivePath))],
                    DatabaseRestoreMode.ReplaceExistingDatabase, false, plan.Plan!),
                new ThrowingProgress<RestoreProgress>(thrown), default);

            Assert.Equal(DatabaseRestoreStatus.Failed, result.Status);
            Assert.Equal(RestoreFailureKind.FileRestoreFailed, result.Failure!.Kind);
            Assert.Equal(expectedReason, result.Failure.ReasonCode);
            Assert.Equal(expectedAgentCode, RestoreFailureMapping.Map(result.Failure.ReasonCode, result.Failure.Cause, result.Failure.Kind));
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [LinuxFact]
    public async Task PreCheckRestoreAsync_with_unwritable_root_probes_only_chosen_writable_paths()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var temp = Path.Combine(Path.GetTempPath(), "bp-chosen-ro-root-" + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(temp, "target");
        Directory.CreateDirectory(Path.Combine(target, "sub"));
        File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(target) }, archives, TimeProvider.System);
            var report = await engine.PreCheckRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestorePreCheckRequest("files", DatabaseRestoreMode.ReplaceExistingDatabase, false, 100)
                {
                    Files = new FileRestoreSelection(["sub/doc.txt"], "", ["sub"])
                }, default);
            Assert.True(report.CanProceed);
            Assert.Equal(["sub"], Directory.GetFileSystemEntries(target).Select(path => Path.GetFileName(path)!).ToArray());
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(target, "sub")));
        }
        finally
        {
            File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(temp, recursive: true);
        }
    }

    [LinuxFact]
    public async Task PreCheckRestoreAsync_with_all_files_checks_only_job_source_paths_below_unwritable_root()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var temp = Path.Combine(Path.GetTempPath(), "bp-all-files-ro-root-" + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(temp, "target");
        Directory.CreateDirectory(Path.Combine(target, "a"));
        Directory.CreateDirectory(Path.Combine(target, "b"));
        File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(target) }, archives, TimeProvider.System);
            var report = await engine.PreCheckRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestorePreCheckRequest("files", DatabaseRestoreMode.ReplaceExistingDatabase, false, 100)
                {
                    Files = new FileRestoreSelection(null, "", ["a", "b"])
                }, default);
            Assert.True(report.CanProceed);
            Assert.Equal(["a", "b"], Directory.GetFileSystemEntries(target).Select(path => Path.GetFileName(path)!).Order().ToArray());
        }
        finally
        {
            File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(temp, recursive: true);
        }
    }

    [LinuxFact]
    public async Task PreCheckRestoreAsync_refuses_one_unwritable_chosen_folder_and_names_it()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var temp = Path.Combine(Path.GetTempPath(), "bp-one-ro-chosen-" + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(temp, "target");
        Directory.CreateDirectory(Path.Combine(target, "a"));
        Directory.CreateDirectory(Path.Combine(target, "b"));
        var blocked = Path.Combine(target, "b");
        File.SetUnixFileMode(blocked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(target) }, archives, TimeProvider.System);
            var report = await engine.PreCheckRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestorePreCheckRequest("files", DatabaseRestoreMode.ReplaceExistingDatabase, false, 100)
                {
                    Files = new FileRestoreSelection(["a/doc.txt", "b/doc.txt"], "", ["a", "b"])
                }, default);
            Assert.False(report.CanProceed);
            var item = Assert.Single(report.Items, entry => entry.CheckId == "file-system.target-writable");
            Assert.Equal(BackupPreCheckStatus.Failed, item.Status);
            Assert.Equal(RestoreReasonCodes.FileTargetNotWritable, item.ReasonCode);
            Assert.Contains("b", item.Message);
            Assert.Equal("b", item.FailureDetail);
            Assert.Empty(Directory.GetFileSystemEntries(blocked));
        }
        finally
        {
            File.SetUnixFileMode(blocked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(temp, recursive: true);
        }
    }

    [LinuxFact]
    public async Task PreCheckRestoreAsync_checks_alternate_place_without_probing_unrelated_folders()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var temp = Path.Combine(Path.GetTempPath(), "bp-alt-ro-" + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(temp, "target");
        Directory.CreateDirectory(Path.Combine(target, "alt"));
        Directory.CreateDirectory(Path.Combine(target, "other"));
        File.SetUnixFileMode(Path.Combine(target, "other"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(target) }, archives, TimeProvider.System);
            var report = await engine.PreCheckRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestorePreCheckRequest("files", DatabaseRestoreMode.NewDatabase, false, 100)
                {
                    Files = new FileRestoreSelection(["doc.txt"], "alt", ["doc.txt"])
                }, default);
            Assert.True(report.CanProceed);
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(target, "alt")));
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(target, "other")));
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [LinuxFact]
    public async Task RestoreAsync_stages_next_to_writable_folder_on_unwritable_root()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var temp = Path.Combine(Path.GetTempPath(), "bp-stage-ro-root-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(temp, "source");
        var staging = Path.Combine(temp, "staging");
        var target = Path.Combine(temp, "target");
        Directory.CreateDirectory(Path.Combine(source, "sub"));
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(Path.Combine(target, "sub"));
        await File.WriteAllTextAsync(Path.Combine(source, "sub", "doc.txt"), "restored");
        File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var (_, archivePath) = await archives.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(target) }, archives, TimeProvider.System);
            var inspection = await engine.InspectBackupAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestoreInspectionRequest(new DatabaseServerPath(archivePath), false, agentFile: new AgentPath(archivePath)), default);
            Assert.Equal(["sub"], inspection.Inspection!.SourceFolders);
            var plan = await engine.PlanRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestorePlanRequest("files", DatabaseRestoreMode.ReplaceExistingDatabase, false, inspection.Inspection!), default);
            var result = await engine.ExecuteRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new DatabaseRestoreRequest("files", [new DatabaseRestoreStep(new DatabaseServerPath(archivePath), inspection.Inspection!, new AgentPath(archivePath))],
                    DatabaseRestoreMode.ReplaceExistingDatabase, false, plan.Plan!), null, default);
            Assert.Equal(DatabaseRestoreStatus.Succeeded, result.Status);
            Assert.Equal("restored", await File.ReadAllTextAsync(Path.Combine(target, "sub", "doc.txt")));
            Assert.Equal(["sub"], Directory.GetFileSystemEntries(target).Select(path => Path.GetFileName(path)!).ToArray());
            Assert.Equal(["doc.txt"], Directory.GetFileSystemEntries(Path.Combine(target, "sub")).Select(path => Path.GetFileName(path)!).ToArray());
        }
        finally
        {
            File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(temp, recursive: true);
        }
    }

    [LinuxFact]
    public async Task PlanRestoreAsync_checks_only_direct_parent_of_files_and_skips_empty_existing_folders()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var temp = Path.Combine(Path.GetTempPath(), "bp-plan-direct-parent-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(temp, "source");
        var staging = Path.Combine(temp, "staging");
        var target = Path.Combine(temp, "target");
        Directory.CreateDirectory(Path.Combine(source, "srv", "data"));
        Directory.CreateDirectory(Path.Combine(source, "srv", "empty"));
        Directory.CreateDirectory(staging);
        var writable = Path.Combine(target, "srv", "data");
        Directory.CreateDirectory(writable);
        var emptyDir = Path.Combine(target, "srv", "empty");
        Directory.CreateDirectory(emptyDir);
        await File.WriteAllTextAsync(Path.Combine(source, "srv", "data", "x.txt"), "payload");
        File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        File.SetUnixFileMode(Path.Combine(target, "srv"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        File.SetUnixFileMode(emptyDir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var (_, archivePath) = await archives.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(target) }, archives, TimeProvider.System);
            var inspection = await engine.InspectBackupAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestoreInspectionRequest(new DatabaseServerPath(archivePath), false, agentFile: new AgentPath(archivePath)), default);
            Assert.Equal(["srv/data"], inspection.Inspection!.SourceFolders);
            var plan = await engine.PlanRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestorePlanRequest("files", DatabaseRestoreMode.ReplaceExistingDatabase, false, inspection.Inspection!), default);
            Assert.True(plan.Report.CanProceed);
        }
        finally
        {
            File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(Path.Combine(target, "srv"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(emptyDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(temp, recursive: true);
        }
    }

    [LinuxFact]
    public async Task PreCheckRestoreAsync_allows_existing_chosen_file_when_overwriting()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var temp = Path.Combine(Path.GetTempPath(), "bp-chosen-existing-file-" + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(temp, "target");
        Directory.CreateDirectory(Path.Combine(target, "sub"));
        await File.WriteAllTextAsync(Path.Combine(target, "sub", "doc.txt"), "old");
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(target) }, archives, TimeProvider.System);
            var overwrite = await engine.PreCheckRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestorePreCheckRequest("files", DatabaseRestoreMode.ReplaceExistingDatabase, false, 100)
                {
                    Files = new FileRestoreSelection(["sub/doc.txt"], "", ["sub/doc.txt"])
                }, default);
            Assert.True(overwrite.CanProceed);
            var noOverwrite = await engine.PreCheckRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestorePreCheckRequest("files", DatabaseRestoreMode.NewDatabase, false, 100)
                {
                    Files = new FileRestoreSelection(["sub/doc.txt"], "", ["sub/doc.txt"])
                }, default);
            Assert.False(noOverwrite.CanProceed);
            Assert.Equal(RestoreReasonCodes.FileTargetExists,
                Assert.Single(noOverwrite.Items, entry => entry.CheckId == "file-system.target-writable").ReasonCode);
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [LinuxFact]
    public void ChooseStagingBase_stops_after_candidate_limit()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var temp = Path.Combine(Path.GetTempPath(), "bp-staging-cap-" + Guid.NewGuid().ToString("N"));
        var candidates = new List<string>();
        for (var index = 0; index < 150; index++)
        {
            var dir = Path.Combine(temp, $"d-{index:D3}");
            Directory.CreateDirectory(dir);
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            candidates.Add(Path.Combine(dir, "file.txt"));
        }
        File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var writableDir = Path.GetDirectoryName(candidates[120])!;
        try
        {
            var provider = new FileSystemBackupProvider([], null);
            var volume = temp;
            Assert.Throws<FileAccessFailureException>(() => provider.ChooseStagingBase(volume, candidates));
            File.SetUnixFileMode(writableDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Assert.StartsWith(writableDir, provider.ChooseStagingBase(volume, candidates, maxCandidates: 300));
        }
        finally
        {
            File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            foreach (var candidate in candidates)
                File.SetUnixFileMode(Path.GetDirectoryName(candidate)!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(temp, recursive: true);
        }
    }

    [LinuxFact]
    public void Staging_volume_keys_separate_distinct_mounts()
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.NotEqual(FileSystemBackupProvider.VolumeKey("/tmp/a"), FileSystemBackupProvider.VolumeKey("/dev/shm/a"));
    }

    [LinuxFact]
    public async Task RestoreAsync_stages_each_mount_separately()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var suffix = Guid.NewGuid().ToString("N");
        var firstDir = "/tmp/bp-mount-" + suffix;
        var secondDir = "/dev/shm/bp-mount-" + suffix;
        var source = Path.Combine("/tmp", "bp-mount-src-" + suffix);
        var staging = Path.Combine("/tmp", "bp-mount-stage-" + suffix);
        Directory.CreateDirectory(Path.Combine(source, "tmp", "bp-mount-" + suffix));
        Directory.CreateDirectory(Path.Combine(source, "dev", "shm", "bp-mount-" + suffix));
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(Path.Combine(source, "tmp", "bp-mount-" + suffix, "a.txt"), "on-tmp");
        await File.WriteAllTextAsync(Path.Combine(source, "dev", "shm", "bp-mount-" + suffix, "b.txt"), "on-shm");
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var (_, archivePath) = await archives.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            var firstRelative = firstDir.TrimStart('/');
            var secondRelative = secondDir.TrimStart('/');
            await archives.RestoreAsync(archivePath, "/", true, [firstRelative, secondRelative], null, default);
            Assert.Equal("on-tmp", await File.ReadAllTextAsync(Path.Combine(firstDir, "a.txt")));
            Assert.Equal("on-shm", await File.ReadAllTextAsync(Path.Combine(secondDir, "b.txt")));
            Assert.Equal(["a.txt"], Directory.GetFileSystemEntries(firstDir).Select(path => Path.GetFileName(path)!).ToArray());
            Assert.Equal(["b.txt"], Directory.GetFileSystemEntries(secondDir).Select(path => Path.GetFileName(path)!).ToArray());
        }
        finally
        {
            if (Directory.Exists(firstDir)) Directory.Delete(firstDir, recursive: true);
            if (Directory.Exists(secondDir)) Directory.Delete(secondDir, recursive: true);
            Directory.Delete(source, recursive: true);
            Directory.Delete(staging, recursive: true);
        }
    }

    [LinuxFact]
    public async Task PlanRestoreAsync_checks_only_folders_covered_by_selected_paths()
    {
        if (!OperatingSystem.IsLinux() || Environment.UserName == "root") return;
        var temp = Path.Combine(Path.GetTempPath(), "bp-plan-selected-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(temp, "source");
        var staging = Path.Combine(temp, "staging");
        var target = Path.Combine(temp, "target");
        Directory.CreateDirectory(Path.Combine(source, "private"));
        Directory.CreateDirectory(Path.Combine(source, "writable"));
        Directory.CreateDirectory(Path.Combine(target, "private"));
        Directory.CreateDirectory(Path.Combine(target, "writable"));
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(Path.Combine(source, "private", "secret.txt"), "s");
        await File.WriteAllTextAsync(Path.Combine(source, "writable", "doc.txt"), "w");
        File.SetUnixFileMode(Path.Combine(target, "private"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var archives = new FileSystemBackupProvider([], null);
            var (_, archivePath) = await archives.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(target) }, archives, TimeProvider.System);
            var inspection = await engine.InspectBackupAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestoreInspectionRequest(new DatabaseServerPath(archivePath), false, agentFile: new AgentPath(archivePath)), default);
            var plan = await engine.PlanRestoreAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                new RestorePlanRequest("files", DatabaseRestoreMode.NewDatabase, false, inspection.Inspection!,
                    new FileRestoreSelection(["writable/doc.txt"], "")), default);
            Assert.True(plan.Report.CanProceed, string.Join("; ", plan.Report.Items.Select(i => i.Message)));
        }
        finally
        {
            File.SetUnixFileMode(Path.Combine(target, "private"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(temp, recursive: true);
        }
    }

    private sealed class PreCheckFailingProvider(string reasonCode, BackupFailureCause cause, string failureDetail) : IDatabaseBackupProvider
    {
        public DatabaseEngineId Engine { get; } = new("file-system");
        public Task<DatabaseInstanceDiscovery> DiscoverAsync(DatabaseConnectionSettings connection, DatabaseCredential credential, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<BackupPreCheckReport> PreCheckFullBackupAsync(DatabaseConnectionSettings connection, DatabaseCredential credential, FullBackupPreCheckRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new BackupPreCheckReport([new BackupPreCheckItem("file-system.source", BackupPreCheckStatus.Failed, reasonCode, "failed", cause) { FailureDetail = failureDetail }]));
        public Task<FullBackupResult> ExecuteFullBackupAsync(DatabaseConnectionSettings connection, DatabaseCredential credential, FullBackupRequest request, IProgress<BackupPlatform.BackupProviders.Abstractions.Database.BackupProgress>? progress, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class ThrowingProgress<T>(Exception error) : IProgress<T>
    {
        public void Report(T value) => throw error;
    }
}
