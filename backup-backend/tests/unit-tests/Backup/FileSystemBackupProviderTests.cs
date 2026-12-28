using BackupPlatform.Domain.Backups;
using System.IO.Compression;
using System.Text.Json;
using BackupPlatform.BackupProviders.Abstractions;
using BackupPlatform.BackupProviders.FileSystem;
using BackupPlatform.Agent.Core.Backup;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BackupPlatform.UnitTests.Backup;

public sealed class FileSystemBackupProviderTests
{
    [Fact]
    public async Task File_precheck_uses_selected_files_and_rejects_insufficient_staging_before_backup()
    {
        using var harness = new PipelineHarness();
        var source = Path.Combine(Path.GetTempPath(), "bp-file-selection-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(source);
        try
        {
            Directory.CreateDirectory(Path.Combine(source, "selected"));
            await File.WriteAllBytesAsync(Path.Combine(source, "selected", "keep.txt"), new byte[100]);
            await File.WriteAllBytesAsync(Path.Combine(source, "selected", "ignore.log"), new byte[200]);
            await File.WriteAllBytesAsync(Path.Combine(source, "other.txt"), new byte[300]);
            var selection = new FileBackupSelection(["selected"], ["**"], ["**/*.log"], "Skip");
            var archives = new FileSystemBackupProvider([], OperatingSystem.IsWindows() ? new RecordingWindowsPermissions() : null);
            Assert.Equal(100, archives.EstimateSize(source, selection, default));
            var free = new AgentStagingDirectory(harness.Staging.AgentDirectory).Inspect().FreeBytes!.Value;
            var multiplier = (double)free + 1;
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(source) }, archives, TimeProvider.System, multiplier);
            var pipeline = new DatabaseBackupPipeline([engine], [harness.Storage], new PassThroughArtifactPreparer(), NullLogger<DatabaseBackupPipeline>.Instance);
            var request = new DatabaseBackupPipelineRequest(engine.Engine, new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                "files", harness.Staging, StorageProviderId.Local, new StorageObjectKey("files"), new FullBackupOptions { Files = selection });
            var result = await pipeline.RunFullBackupAsync(request, null, default);
            Assert.Equal(DatabaseBackupStatus.Failed, result.Status);
            Assert.Equal("staging-insufficient-space", result.Failure!.ReasonCode);
            Assert.Contains("bytes free", result.Failure.Message);
            Assert.True(result.Failure.StagingNeededBytes > result.Failure.StagingAvailableBytes);
            Assert.True(result.Failure.StagingAvailableBytes >= 0);
            Assert.Contains("bytes (", result.Failure.Message);
            Assert.Contains("No backup was started", result.Failure.Message);
            Assert.Empty(harness.StagedFiles);
            Assert.Empty(harness.Storage.Objects);
        }
        finally { Directory.Delete(source, recursive: true); }
    }

    [LinuxFact]
    public async Task File_size_estimate_does_not_follow_symlinks()
    {
        var source = Path.Combine(Path.GetTempPath(), "bp-file-links-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(source);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(source, "file"), new byte[10]);
            Directory.CreateSymbolicLink(Path.Combine(source, "link"), Path.GetTempPath());
            var archives = new FileSystemBackupProvider([], null);
            Assert.Equal(10, archives.EstimateSize(source, new FileBackupSelection([], [], [], "Preserve"), default));
        }
        finally { Directory.Delete(source, recursive: true); }
    }

    [Fact]
    public async Task Archive_write_failure_removes_partial_file()
    {
        using var harness = new PipelineHarness();
        var source = Path.Combine(Path.GetTempPath(), "bp-file-full-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(source);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(source, "data"), new byte[1024]);
            var archives = new FileSystemBackupProvider([], OperatingSystem.IsWindows() ? new RecordingWindowsPermissions() : null);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(source) }, archives, TimeProvider.System);
            var request = new FullBackupRequest("files", harness.Staging, "backup.zip", new FullBackupOptions
            {
                Files = new FileBackupSelection([], [], [], "Skip")
            }, onFailure: StagingFailurePolicy.Keep);
            var result = await engine.ExecuteFullBackupAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance,
                request, new DiskFullProgress(), default);
            Assert.Equal(FullBackupStatus.Failed, result.Status);
            Assert.Empty(harness.StagedFiles);
        }
        finally { Directory.Delete(source, recursive: true); }
    }

    [Fact]
    public async Task A_file_backup_stamps_its_times_from_the_clock_of_the_request()
    {
        using var harness = new PipelineHarness();
        var source = Path.Combine(Path.GetTempPath(), "bp-file-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(source);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(source, "data"), new byte[1024]);
            var archives = new FileSystemBackupProvider([], OperatingSystem.IsWindows() ? new RecordingWindowsPermissions() : null);
            var engine = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(source) }, archives, TimeProvider.System);
            var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var request = new FullBackupRequest("files", harness.Staging, "backup.zip", new FullBackupOptions
            {
                Files = new FileBackupSelection([], [], [], "Skip")
            }) { Clock = clock };

            var result = await engine.ExecuteFullBackupAsync(new(new DatabaseEndpoint("localhost")), IntegratedDatabaseCredential.Instance, request, null, default);

            Assert.Equal((clock.GetUtcNow(), clock.GetUtcNow()), (result.StartedAt, result.FinishedAt));
        }
        finally { Directory.Delete(source, recursive: true); }
    }

    private sealed class DiskFullProgress : IProgress<BackupProgress>
    {
        public void Report(BackupProgress value) => throw new IOException("disk full");
    }


    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task First_file_backup_is_measured_before_upload_and_refusal_deletes_staging(bool upload)
    {
        using var harness = new PipelineHarness();
        var source = Path.Combine(Path.GetTempPath(), "bp-file-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(source);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(source, "data.txt"), "customer data");
            var provider = new FileSystemBackupEngine(new Dictionary<string, FileSystemRoot> { ["files"] = new(source) },
                new FileSystemBackupProvider([], OperatingSystem.IsWindows() ? new RecordingWindowsPermissions() : null), TimeProvider.System);
            var pipeline = new DatabaseBackupPipeline([provider], [harness.Storage], new PassThroughArtifactPreparer(),
                NullLogger<DatabaseBackupPipeline>.Instance);
            long measured = 0;
            var request = new DatabaseBackupPipelineRequest(provider.Engine, new(new DatabaseEndpoint("localhost")),
                IntegratedDatabaseCredential.Instance, "files", harness.Staging, StorageProviderId.Local, new StorageObjectKey("files"),
                new FullBackupOptions { Files = new FileBackupSelection([], [], [], "Skip") }, stagingOnFailure: StagingFailurePolicy.Keep)
            {
                QuotaDecisionRequired = true,
                DecideQuotaAsync = (size, _) =>
                {
                    measured = size;
                    Assert.Empty(harness.Storage.Objects);
                    return Task.FromResult(upload);
                }
            };
            var result = await pipeline.RunFullBackupAsync(request, null, default);
            Assert.True(measured > 0);
            Assert.Equal(upload ? DatabaseBackupStatus.Succeeded : DatabaseBackupStatus.Failed, result.Status);
            if (upload) Assert.Equal(measured, Assert.Single(harness.Storage.Objects).Value.LongLength);
            else
            {
                Assert.Equal(BackupPipelineReasons.QuotaExceeded, result.Failure!.ReasonCode);
                Assert.Empty(harness.Storage.Objects);
                Assert.Equal(StagingCleanupStatus.Deleted, result.StagingCleanup.Status);
            }
            Assert.Empty(harness.StagedFiles);
            Assert.Equal("customer data", await File.ReadAllTextAsync(Path.Combine(source, "data.txt")));
        }
        finally { Directory.Delete(source, recursive: true); }
    }

    [Fact]
    public async Task CreateBackup_and_Restore_roundtrips_files_preserves_hashes_and_excludes_patterns()
    {
        var temp = Path.Combine(Path.GetTempPath(), "bp-fs-test-" + Guid.NewGuid().ToString("N"));
        var sourceDir = Path.Combine(temp, "source");
        var stagingDir = Path.Combine(temp, "staging");
        var restoreDir = Path.Combine(temp, "restore");
        Directory.CreateDirectory(sourceDir);
        Directory.CreateDirectory(stagingDir);
        Directory.CreateDirectory(restoreDir);

        try
        {
            var file1 = Path.Combine(sourceDir, "keep.txt");
            var file2 = Path.Combine(sourceDir, "ignored.log");
            var subDir = Path.Combine(sourceDir, "sub");
            Directory.CreateDirectory(subDir);
            var file3 = Path.Combine(subDir, "data.bin");

            await File.WriteAllTextAsync(file1, "keep this content");
            await File.WriteAllTextAsync(file2, "log content");
            await File.WriteAllBytesAsync(file3, new byte[] { 1, 2, 3, 4, 5 });

            var sut = new FileSystemBackupProvider([], OperatingSystem.IsWindows() ? new RecordingWindowsPermissions() : null);
            var source = new FileSystemBackupSource(
                sourceDir,
                Includes: ["**"],
                Excludes: ["*.log"]);

            var (manifest, archivePath) = await sut.CreateBackupAsync(source, stagingDir, null, CancellationToken.None);

            Assert.Contains(manifest.Files, f => f.RelativePath == "keep.txt");
            Assert.Contains(manifest.Files, f => f.RelativePath == "sub/data.bin");
            Assert.DoesNotContain(manifest.Files, f => f.RelativePath == "ignored.log");

            await sut.RestoreAsync(archivePath, restoreDir, overwrite: true, selectedFiles: null, null, CancellationToken.None);

            Assert.True(File.Exists(Path.Combine(restoreDir, "keep.txt")));
            Assert.True(File.Exists(Path.Combine(restoreDir, "sub", "data.bin")));
            Assert.False(File.Exists(Path.Combine(restoreDir, "ignored.log")));
            Assert.Equal("keep this content", await File.ReadAllTextAsync(Path.Combine(restoreDir, "keep.txt")));
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, await File.ReadAllBytesAsync(Path.Combine(restoreDir, "sub", "data.bin")));
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [LinuxFact]
    public async Task Names_with_emoji_and_reserved_characters_are_backed_up_verified_and_restored()
    {
        var temp = Path.Combine(Path.GetTempPath(), "bp-unicode-names-" + Guid.NewGuid().ToString("N"));
        var sourceDir = Path.Combine(temp, "source");
        var stagingDir = Path.Combine(temp, "staging");
        var restoreDir = Path.Combine(temp, "restore");
        Directory.CreateDirectory(Path.Combine(sourceDir, "Fotoğraflar 📷"));
        Directory.CreateDirectory(stagingDir);
        Directory.CreateDirectory(restoreDir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(sourceDir, "rapor 📷.txt"), "report");
            await File.WriteAllTextAsync(Path.Combine(sourceDir, "Fotoğraflar 📷", "a.jpg"), "photo");
            await File.WriteAllTextAsync(Path.Combine(sourceDir, "12:30.log"), "colon");
            await File.WriteAllTextAsync(Path.Combine(sourceDir, "back\\slash.txt"), "backslash");
            await File.WriteAllTextAsync(Path.Combine(sourceDir, "bidi \u202Eexe.txt"), "bidi");
            var sut = new FileSystemBackupProvider([], null);
            var (manifest, archivePath) = await sut.CreateBackupAsync(new FileSystemBackupSource(sourceDir, ["**"], []), stagingDir, null, CancellationToken.None);
            Assert.Empty(manifest.Skipped ?? []);
            Assert.Contains(manifest.Files, f => f.RelativePath == "rapor 📷.txt");
            Assert.Contains(manifest.Files, f => f.RelativePath == "Fotoğraflar 📷/a.jpg");
            Assert.Contains(manifest.Files, f => f.RelativePath == "bidi \u202Eexe.txt");
            await sut.InspectAsync(archivePath, default, true);
            await sut.RestoreAsync(archivePath, restoreDir, overwrite: true, selectedFiles: null, null, CancellationToken.None);
            Assert.Equal("report", await File.ReadAllTextAsync(Path.Combine(restoreDir, "rapor 📷.txt")));
            Assert.Equal("photo", await File.ReadAllTextAsync(Path.Combine(restoreDir, "Fotoğraflar 📷", "a.jpg")));
            Assert.Equal("colon", await File.ReadAllTextAsync(Path.Combine(restoreDir, "12:30.log")));
            Assert.Equal("backslash", await File.ReadAllTextAsync(Path.Combine(restoreDir, "back\\slash.txt")));
            Assert.Equal("bidi", await File.ReadAllTextAsync(Path.Combine(restoreDir, "bidi \u202Eexe.txt")));
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task Backup_with_colon_name_restores_other_files_under_windows_name_rules()
    {
        var temp = Path.Combine(Path.GetTempPath(), "bp-h1-" + Guid.NewGuid().ToString("N"));
        var sourceDir = Path.Combine(temp, "source");
        var stagingDir = Path.Combine(temp, "staging");
        var restoreDir = Path.Combine(temp, "restore");
        Directory.CreateDirectory(sourceDir);
        Directory.CreateDirectory(stagingDir);
        Directory.CreateDirectory(restoreDir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(sourceDir, "12:30.log"), "clock");
            await File.WriteAllTextAsync(Path.Combine(sourceDir, "normal.txt"), "normal");
            var sut = new FileSystemBackupProvider([], null);
            var (_, archivePath) = await sut.CreateBackupAsync(new FileSystemBackupSource(sourceDir, Includes: ["**"], Excludes: []), stagingDir, null, CancellationToken.None);

            FileSystemBackupProvider.WindowsNameRulesOverride.Value = true;
            try
            {
                await sut.InspectAsync(archivePath, CancellationToken.None);
                await Assert.ThrowsAsync<InvalidDataException>(() => sut.RestoreAsync(archivePath, restoreDir, overwrite: true, selectedFiles: ["12:30.log"], null, CancellationToken.None));
                Assert.Empty(Directory.EnumerateFileSystemEntries(restoreDir));
                await sut.RestoreAsync(archivePath, restoreDir, overwrite: true, selectedFiles: ["normal.txt"], null, CancellationToken.None);
            }
            finally
            {
                FileSystemBackupProvider.WindowsNameRulesOverride.Value = null;
            }
            Assert.Equal("normal", await File.ReadAllTextAsync(Path.Combine(restoreDir, "normal.txt")));
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task A_corrupt_selected_file_is_rejected_before_existing_targets_are_changed()
    {
        var root = Path.Combine(Path.GetTempPath(), "bp-corrupt-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        var target = Path.Combine(root, "target");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(target);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(source, "data.txt"), "trusted data");
            await File.WriteAllTextAsync(Path.Combine(target, "data.txt"), "existing original");
            var provider = new FileSystemBackupProvider([], OperatingSystem.IsWindows() ? new RecordingWindowsPermissions() : null);
            var (_, archivePath) = await provider.CreateBackupAsync(new(source, ["**"], []), staging, null, default);
            using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Update))
            {
                archive.GetEntry("content/data.txt")!.Delete();
                using var writer = new StreamWriter(archive.CreateEntry("content/data.txt").Open());
                writer.Write("corrupt data");
            }
            await Assert.ThrowsAsync<InvalidDataException>(() => provider.RestoreAsync(archivePath, target, true, null, null, default));
            Assert.Equal("existing original", await File.ReadAllTextAsync(Path.Combine(target, "data.txt")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Selected_directory_restore_does_not_restore_unselected_siblings()
    {
        var root = Path.Combine(Path.GetTempPath(), "bp-selection-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        var target = Path.Combine(root, "target");
        Directory.CreateDirectory(Path.Combine(source, "selected"));
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(target);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(source, "selected", "data.txt"), "selected content");
            await File.WriteAllTextAsync(Path.Combine(source, "other.txt"), "not selected");
            var provider = new FileSystemBackupProvider([], OperatingSystem.IsWindows() ? new RecordingWindowsPermissions() : null);
            var (_, archivePath) = await provider.CreateBackupAsync(new(source, ["**/*.txt"], []), staging, null, default);
            await provider.RestoreAsync(archivePath, target, false, ["selected"], null, default);
            Assert.Equal("selected content", await File.ReadAllTextAsync(Path.Combine(target, "selected", "data.txt")));
            Assert.False(File.Exists(Path.Combine(target, "other.txt")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Windows_access_metadata_roundtrips_and_is_applied_before_files_are_installed()
    {
        var root = Path.Combine(Path.GetTempPath(), "bp-acl-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        var target = Path.Combine(root, "target");
        Directory.CreateDirectory(Path.Combine(source, "private"));
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(target);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(source, "private", "data.txt"), "restricted data");
            var permissions = new RecordingWindowsPermissions();
            var provider = new FileSystemBackupProvider([], permissions);
            var (manifest, archivePath) = await provider.CreateBackupAsync(new(source, ["**"], []), staging, null, default);
            Assert.All(manifest.Files, entry =>
            {
                Assert.Equal(RecordingWindowsPermissions.Descriptor, entry.WindowsAccessControl);
                Assert.Null(entry.UnixMode);
            });
            var inspected = await provider.InspectAsync(archivePath, default);
            Assert.Equal(manifest.Files.ToArray(), inspected.Files.ToArray());

            await provider.RestoreAsync(archivePath, target, false, null, null, default);

            Assert.Equal(2, permissions.Applied.Count);
            var file = Assert.Single(permissions.Applied, entry => !entry.Directory);
            Assert.Equal("file-0", Path.GetFileName(file.Path));
            Assert.StartsWith(target + Path.DirectorySeparatorChar + ".bp-restore-", file.Path);
            Assert.Equal(Path.Combine(target, "private"), Assert.Single(permissions.Applied, entry => entry.Directory).Path);
            Assert.Equal("restricted data", await File.ReadAllTextAsync(Path.Combine(target, "private", "data.txt")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Invalid_windows_access_metadata_is_rejected_before_overwriting_existing_files()
    {
        var root = Path.Combine(Path.GetTempPath(), "bp-acl-invalid-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        var target = Path.Combine(root, "target");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(target);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(source, "data.txt"), "replacement");
            await File.WriteAllTextAsync(Path.Combine(target, "data.txt"), "original");
            var permissions = new RecordingWindowsPermissions();
            var provider = new FileSystemBackupProvider([], permissions);
            var (_, archivePath) = await provider.CreateBackupAsync(new(source, ["**"], []), staging, null, default);
            permissions.RejectDescriptor = true;

            await Assert.ThrowsAsync<InvalidDataException>(() => provider.RestoreAsync(archivePath, target, true, null, null, default));

            Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(target, "data.txt")));
            Assert.Empty(permissions.Applied);
            Assert.Empty(Directory.EnumerateDirectories(target));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("a/..", false)]
    [InlineData("a/..", true)]
    [InlineData("dir/../a/..", false)]
    [InlineData("a/../data.txt", false)]
    [InlineData("a", false)]
    [InlineData("x", false)]
    [InlineData("x/..", false)]
    public async Task Planned_link_chains_are_rejected_before_any_destination_replacement(string linkTarget, bool reverseLinks)
    {
        var root = Path.Combine(Path.GetTempPath(), "bp-planned-links-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        var target = Path.Combine(root, "target");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(Path.Combine(target, "dir"));
        try
        {
            await File.WriteAllTextAsync(Path.Combine(source, "data.txt"), "replacement");
            await File.WriteAllTextAsync(Path.Combine(target, "data.txt"), "original");
            var permissions = new RecordingWindowsPermissions();
            var provider = new FileSystemBackupProvider([], permissions);
            var (_, archivePath) = await provider.CreateBackupAsync(new(source, ["**"], []), staging, null, default);
            FileManifestEntry[] links =
            [
                new("a", 0, "", DateTimeOffset.UtcNow, IsSymlink: true, SymlinkTarget: ".", IsDirectory: true),
                new("x", 0, "", DateTimeOffset.UtcNow, IsSymlink: true, SymlinkTarget: linkTarget, IsDirectory: true)
            ];
            AddManifestLinks(archivePath, reverseLinks ? links.Reverse().ToArray() : links);

            var error = await Assert.ThrowsAsync<InvalidDataException>(() => provider.RestoreAsync(archivePath, target, true, null, null, default));
            Assert.Equal("A symbolic link target traverses another symbolic link or reparse point.", error.Message);

            Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(target, "data.txt")));
            Assert.Empty(permissions.Applied);
            Assert.Equal(["data.txt", "dir"], Directory.EnumerateFileSystemEntries(target).Select(path => Path.GetFileName(path)!).Order().ToArray());
            await provider.RestoreAsync(archivePath, target, true, ["data.txt"], null, default);
            Assert.Equal("replacement", await File.ReadAllTextAsync(Path.Combine(target, "data.txt")));
            await Assert.ThrowsAsync<InvalidDataException>(() => provider.RestoreAsync(archivePath, target, true, ["a", "x"], null, default));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [LinuxFact]
    public async Task Existing_links_hidden_by_dotdot_are_rejected_including_dangling_and_cyclic_links()
    {
        foreach (var existingTarget in new[] { ".", "../outside", "missing", "a" })
        foreach (var linkTarget in new[] { "a/..", "a/../data.txt", "dir/../a/../data.txt" })
        {
            var root = Path.Combine(Path.GetTempPath(), "bp-existing-links-" + Guid.NewGuid().ToString("N"));
            var source = Path.Combine(root, "source");
            var staging = Path.Combine(root, "staging");
            var target = Path.Combine(root, "target");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(staging);
            Directory.CreateDirectory(Path.Combine(target, "dir"));
            Directory.CreateDirectory(Path.Combine(root, "outside"));
            try
            {
                await File.WriteAllTextAsync(Path.Combine(source, "data.txt"), "replacement");
                await File.WriteAllTextAsync(Path.Combine(target, "data.txt"), "original");
                Directory.CreateSymbolicLink(Path.Combine(target, "a"), existingTarget);
                var permissions = new RecordingWindowsPermissions();
                var provider = new FileSystemBackupProvider([], permissions);
                var (_, archivePath) = await provider.CreateBackupAsync(new(source, ["**"], []), staging, null, default);
                AddManifestLinks(archivePath, new FileManifestEntry("x", 0, "", DateTimeOffset.UtcNow, IsSymlink: true, SymlinkTarget: linkTarget, IsDirectory: true));

                await Assert.ThrowsAnyAsync<IOException>(() => provider.RestoreAsync(archivePath, target, true, null, null, default));

                Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(target, "data.txt")));
                Assert.Equal(existingTarget, new DirectoryInfo(Path.Combine(target, "a")).LinkTarget);
                Assert.Empty(permissions.Applied);
                Assert.False(Directory.Exists(Path.Combine(target, "x")));
            }
            finally { Directory.Delete(root, recursive: true); }
        }
    }

    [LinuxFact]
    public async Task Preserved_confined_links_roundtrip_with_filters_and_explicit_selection()
    {
        var root = Path.Combine(Path.GetTempPath(), "bp-confined-links-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        var target = Path.Combine(root, "target");
        var selectedTarget = Path.Combine(root, "selected-target");
        Directory.CreateDirectory(Path.Combine(source, "sub"));
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(selectedTarget);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(source, "data.txt"), "confined content");
            await File.WriteAllTextAsync(Path.Combine(source, "ignored.log"), "excluded");
            File.CreateSymbolicLink(Path.Combine(source, "sub", "file-link"), "../data.txt");
            Directory.CreateSymbolicLink(Path.Combine(source, "sub", "root-link"), "..");
            File.CreateSymbolicLink(Path.Combine(source, "dangling-link"), "not-created");
            Directory.CreateSymbolicLink(Path.Combine(source, "root-link"), ".");
            var provider = new FileSystemBackupProvider([], null);
            var (manifest, archivePath) = await provider.CreateBackupAsync(
                new(source, ["**"], ["*.log"], FileSymlinkPolicy.Preserve), staging, null, default);

            Assert.Equal(4, manifest.Files.Count(entry => entry.IsSymlink));
            await provider.RestoreAsync(archivePath, target, false, null, null, default);

            Assert.Equal("confined content", await File.ReadAllTextAsync(Path.Combine(target, "sub", "file-link")));
            Assert.Equal("..", new DirectoryInfo(Path.Combine(target, "sub", "root-link")).LinkTarget);
            Assert.Equal(".", new DirectoryInfo(Path.Combine(target, "root-link")).LinkTarget);
            Assert.Equal("not-created", new FileInfo(Path.Combine(target, "dangling-link")).LinkTarget);
            Assert.False(File.Exists(Path.Combine(target, "ignored.log")));
            await provider.RestoreAsync(archivePath, selectedTarget, false, ["sub/file-link"], null, default);
            Assert.Equal("../data.txt", new FileInfo(Path.Combine(selectedTarget, "sub", "file-link")).LinkTarget);
            Assert.False(File.Exists(Path.Combine(selectedTarget, "data.txt")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Backup_and_estimate_exclude_internal_temp_files_and_directories()
    {
        var root = Path.Combine(Path.GetTempPath(), "bp-internal-temp-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(source, "keep.txt"), "12345");
            await File.WriteAllTextAsync(Path.Combine(source, ".bp-write-check-abc"), "probe");
            var restoreTemp = Path.Combine(source, ".bp-restore-xyz");
            Directory.CreateDirectory(restoreTemp);
            await File.WriteAllTextAsync(Path.Combine(restoreTemp, "staged.bin"), "ignored");
            var probeDir = Path.Combine(source, ".bp-write-check-dir-123");
            Directory.CreateDirectory(probeDir);

            var provider = new FileSystemBackupProvider([], OperatingSystem.IsWindows() ? new RecordingWindowsPermissions() : null);
            var estimated = provider.EstimateSize(source, new FileBackupSelection([], ["**"], [], "Skip"), default);
            Assert.Equal(5, estimated);

            var (manifest, archivePath) = await provider.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            var entry = Assert.Single(manifest.Files);
            Assert.Equal("keep.txt", entry.RelativePath);
            using var archive = ZipFile.OpenRead(archivePath);
            Assert.Equal(["content/keep.txt", "manifest.json"], archive.Entries.Select(e => e.FullName).Order().ToArray());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [LinuxFact]
    public async Task Restore_never_writes_through_a_swapped_directory_symlink()
    {
        var root = Path.Combine(Path.GetTempPath(), "bp-restore-swap-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        var target = Path.Combine(root, "target");
        var outside = Path.Combine(root, "outside");
        Directory.CreateDirectory(Path.Combine(source, "sub"));
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(Path.Combine(target, "sub"));
        Directory.CreateDirectory(outside);
        try
        {
            for (var index = 0; index < 200; index++)
                await File.WriteAllTextAsync(Path.Combine(source, "sub", $"doc-{index}.txt"), "payload");
            var provider = new FileSystemBackupProvider([], null);
            var (_, archivePath) = await provider.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            var sub = Path.Combine(target, "sub");
            var held = Path.Combine(root, "held-sub");
            for (var attempt = 0; attempt < 60; attempt++)
            {
                if (Directory.Exists(target)) Directory.Delete(target, true);
                if (Directory.Exists(held)) Directory.Delete(held, true);
                Directory.CreateDirectory(sub);
                var stop = false;
                var swapper = new Thread(() =>
                {
                    while (!Volatile.Read(ref stop) && !File.Exists(Path.Combine(sub, "doc-0.txt"))) { }
                    if (Volatile.Read(ref stop)) return;
                    Thread.SpinWait(attempt * 5000);
                    try
                    {
                        Directory.Move(sub, held);
                        Directory.CreateSymbolicLink(sub, outside);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                });
                swapper.Start();
                try
                {
                    await provider.RestoreAsync(archivePath, target, overwrite: true, null, null, default);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileAccessFailureException or AggregateException)
                {
                }
                finally
                {
                    Volatile.Write(ref stop, true);
                    swapper.Join(TimeSpan.FromSeconds(5));
                }
                Assert.Empty(Directory.GetFiles(outside));
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [LinuxFact]
    public async Task Restore_stages_in_agent_staging_folder_when_on_same_filesystem()
    {
        var root = Path.Combine(Path.GetTempPath(), "bp-restore-stage-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        var target = Path.Combine(root, "target");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(target);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(source, "doc.txt"), "payload");
            var provider = new FileSystemBackupProvider([], null);
            var (_, archivePath) = await provider.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], []), staging, null, default);
            var sawRestoreTempInTarget = false;
            var progress = new InlineProgress<long>(_ =>
            {
                if (Directory.GetDirectories(target, ".bp-restore-*").Length > 0)
                    sawRestoreTempInTarget = true;
            });
            await provider.RestoreAsync(archivePath, target, overwrite: false, null, progress, default);
            Assert.False(sawRestoreTempInTarget);
            Assert.Equal("payload", await File.ReadAllTextAsync(Path.Combine(target, "doc.txt")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [LinuxFact]
    public void Linux_restore_session_refuses_symlink_swapped_after_check_target()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Path.Combine(Path.GetTempPath(), "bp-linux-session-" + Guid.NewGuid().ToString("N"));
        var staging = Path.Combine(root, "staging");
        var target = Path.Combine(root, "target");
        var outside = Path.Combine(root, "outside");
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(Path.Combine(target, "sub"));
        Directory.CreateDirectory(outside);
        try
        {
            using IRestoreTargetSession session = new LinuxRestoreTargetSession(new RestoreTargetSessionOptions(target, "", staging, null));
            session.CheckTarget("sub/doc.txt", isDirectory: false, isSymlink: false, overwrite: true);
            using (var stream = session.OpenStageWrite("sub/doc.txt", out var token))
            {
                stream.Write("payload"u8);
                stream.Flush(flushToDisk: true);
            }
            var sub = Path.Combine(target, "sub");
            Directory.Delete(sub);
            Directory.CreateSymbolicLink(sub, outside);
            Assert.Throws<UnauthorizedAccessException>(() =>
                session.InstallFile("file-0", "sub/doc.txt", overwrite: true, DateTimeOffset.UtcNow, null, null, out _));
            Assert.False(File.Exists(Path.Combine(outside, "doc.txt")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }

    private static void AddManifestLinks(string archivePath, params FileManifestEntry[] links)
    {
        using var archive = ZipFile.Open(archivePath, ZipArchiveMode.Update);
        var entry = archive.GetEntry("manifest.json")!;
        FileBackupManifest manifest;
        using (var stream = entry.Open()) manifest = JsonSerializer.Deserialize<FileBackupManifest>(stream)!;
        entry.Delete();
        using var output = archive.CreateEntry("manifest.json").Open();
        JsonSerializer.Serialize(output, manifest with { Files = [.. manifest.Files, .. links] });
    }


    [Fact]
    public async Task Literal_excludes_with_wildcard_characters_and_single_files_match_through_the_real_matcher()
    {
        using var harness = new PipelineHarness();
        var root = Path.Combine(Path.GetTempPath(), "bp-literal-excludes-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        var staging = Path.Combine(root, "staging");
        try
        {
            Directory.CreateDirectory(Path.Combine(source, "a*b"));
            Directory.CreateDirectory(Path.Combine(source, "q?r"));
            Directory.CreateDirectory(Path.Combine(source, "[box]"));
            Directory.CreateDirectory(staging);
            await File.WriteAllTextAsync(Path.Combine(source, "a*b", "inside.txt"), "excluded folder");
            await File.WriteAllTextAsync(Path.Combine(source, "q?r", "inside.txt"), "excluded folder");
            await File.WriteAllTextAsync(Path.Combine(source, "[box]", "inside.txt"), "excluded folder");
            await File.WriteAllTextAsync(Path.Combine(source, "keep.txt"), "kept");
            await File.WriteAllTextAsync(Path.Combine(source, "file[1].tmp"), "excluded single file");
            await File.WriteAllTextAsync(Path.Combine(source, "file[1].keep"), "kept beside excluded file");

            var excludes = new[] { @"a\*b/**", @"q\?r/**", @"\[box\]/**", @"file\[1\].tmp" };
            new FileBackupPolicy { Paths = ["."], Excludes = excludes }.Validate();
            var sut = new FileSystemBackupProvider([], OperatingSystem.IsWindows() ? new RecordingWindowsPermissions() : null);
            var (manifest, _) = await sut.CreateBackupAsync(new FileSystemBackupSource(source, ["**"], excludes), staging, null, CancellationToken.None);

            Assert.Equal(2, manifest.Files.Count);
            Assert.Contains(manifest.Files, file => file.RelativePath == "keep.txt");
            Assert.Contains(manifest.Files, file => file.RelativePath == "file[1].keep");
            Assert.Equal(29, sut.EstimateSize(source, new FileBackupSelection(["."], ["**"], excludes, "Skip"), default));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void Filter_escape_of_an_ordinary_character_is_refused_with_the_escape_list()
    {
        var sut = new FileSystemBackupProvider([], null);
        var error = Assert.Throws<ArgumentException>(() => sut.EstimateSize(Path.GetTempPath(), new FileBackupSelection(["."], ["**"], [@"a\b"], "Skip"), default));
        Assert.Contains("Filters may only escape *, ?, [, ] and \\.", error.Message, StringComparison.Ordinal);
    }

    [LinuxFact]
    public async Task Parent_folder_swapped_for_a_link_during_backup_archives_no_file_from_outside()
    {
        var temp = Path.Combine(Path.GetTempPath(), "bp-h3-" + Guid.NewGuid().ToString("N"));
        var sourceDir = Path.Combine(temp, "source");
        var outsideDir = Path.Combine(temp, "outside");
        var stagingDir = Path.Combine(temp, "staging");
        Directory.CreateDirectory(Path.Combine(sourceDir, "a", "sub"));
        Directory.CreateDirectory(Path.Combine(outsideDir, "sub"));
        Directory.CreateDirectory(stagingDir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(sourceDir, "a", "sub", "doc1.txt"), "inside1");
            await File.WriteAllTextAsync(Path.Combine(sourceDir, "a", "sub", "doc2.txt"), "inside2");
            for (var index = 1; index <= 3; index++)
                await File.WriteAllTextAsync(Path.Combine(sourceDir, $"ok{index}.txt"), "fine");
            await File.WriteAllTextAsync(Path.Combine(outsideDir, "sub", "doc1.txt"), "OUTSIDE");
            await File.WriteAllTextAsync(Path.Combine(outsideDir, "sub", "doc2.txt"), "OUTSIDE");
            var swapped = false;
            FileStream Open(string path, string _)
            {
                var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                if (!swapped && path.Contains(Path.Combine("a", "sub")))
                {
                    swapped = true;
                    Directory.Move(Path.Combine(sourceDir, "a"), Path.Combine(temp, "a-away"));
                    Directory.CreateSymbolicLink(Path.Combine(sourceDir, "a"), outsideDir);
                }
                return stream;
            }
            var sut = new FileSystemBackupProvider([], null, Open);
            var (_, archivePath) = await sut.CreateBackupAsync(new(sourceDir, ["**"], []), stagingDir, null, CancellationToken.None);
            using var archive = ZipFile.OpenRead(archivePath);
            foreach (var entry in archive.Entries.Where(entry => entry.FullName.StartsWith("content/", StringComparison.Ordinal)))
                Assert.DoesNotContain("OUTSIDE", await new StreamReader(entry.Open()).ReadToEndAsync());
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [Fact]
    public async Task Staging_estimate_counts_only_the_largest_file_above_the_memory_limit()
    {
        var source = Path.Combine(Path.GetTempPath(), "bp-h4-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(source);
        try
        {
            for (var index = 0; index < 10; index++)
                await File.WriteAllBytesAsync(Path.Combine(source, $"big{index}.bin"), new byte[2 * 1024 * 1024]);
            var archives = new FileSystemBackupProvider([], OperatingSystem.IsWindows() ? new RecordingWindowsPermissions() : null);
            var (total, large) = archives.EstimateStaging(source, new FileBackupSelection([], ["**"], [], "Skip"), default);
            Assert.Equal(20L * 1024 * 1024, total);
            Assert.Equal(2L * 1024 * 1024, large);
        }
        finally { Directory.Delete(source, recursive: true); }
    }

    private sealed class RecordingWindowsPermissions : IWindowsFilePermissions
    {
        internal const string Descriptor = "D:P(A;;FA;;;SY)";
        internal bool RejectDescriptor { get; set; }
        internal List<(string Path, bool Directory)> Applied { get; } = [];
        public string CaptureAccessControl(string path, bool isDirectory) => Descriptor;
        public void ValidateAccessControl(string descriptor)
        {
            if (RejectDescriptor || descriptor != Descriptor) throw new InvalidDataException("Invalid test descriptor.");
        }
        public void ApplyAccessControl(string path, bool isDirectory, string descriptor)
        {
            ValidateAccessControl(descriptor);
            Assert.True(isDirectory ? Directory.Exists(path) : File.Exists(path));
            Applied.Add((path, isDirectory));
        }
        public void CreatePrivateDirectory(string path) => Directory.CreateDirectory(path);
    }
}
