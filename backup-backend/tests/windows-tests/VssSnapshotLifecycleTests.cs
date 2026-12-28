using BackupPlatform.Agent.Platform.Windows.Vss;
using BackupPlatform.SnapshotProviders.Abstractions;
using Xunit;

namespace BackupPlatform.Agent.Platform.Windows.Tests;

[Trait("Category", "Frozen")]
public sealed class VssSnapshotLifecycleTests
{
    private static readonly string SystemRoot = Path.GetPathRoot(Environment.SystemDirectory)!;

    [WindowsFact]
    public async Task The_snapshot_is_readable_by_its_device_path_and_released_once()
    {
        var marker = Path.Combine(SystemRoot, "bp-vss-test-" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(marker, "before");
        try
        {
            await using var snapshot = await new WindowsVssSnapshotProvider().CreateAsync(new SnapshotRequest(SystemRoot, SystemRoot, "attempt-1"), default);
            await File.WriteAllTextAsync(marker, "after");
            Assert.StartsWith(@"\\?\HarddiskVolumeShadowCopy", snapshot.Path, StringComparison.Ordinal);
            Assert.Equal("before", await File.ReadAllTextAsync(Path.Combine(snapshot.Path, Path.GetFileName(marker))));
            await snapshot.DisposeAsync();
            await snapshot.DisposeAsync();
        }
        finally { File.Delete(marker); }
    }

    [WindowsFact]
    public async Task A_source_that_is_not_a_volume_root_is_refused_before_VSS_is_called() =>
        await Assert.ThrowsAsync<ArgumentException>(() => new WindowsVssSnapshotProvider().CreateAsync(new SnapshotRequest(@"C:\Users", SystemRoot, "attempt-2"), default));

    [WindowsFact]
    public async Task A_cancelled_request_creates_nothing() =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new WindowsVssSnapshotProvider().CreateAsync(new SnapshotRequest(SystemRoot, SystemRoot, "attempt-3"), new CancellationToken(true)));

    [WindowsFact]
    public async Task A_nested_source_folder_is_read_through_the_snapshot_of_its_volume_root()
    {
        var folder = Path.Combine(SystemRoot, "bp-vss-nested-" + Guid.NewGuid().ToString("N"), "inner");
        var staging = Path.Combine(Path.GetTempPath(), "bp-vss-staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(Path.Combine(folder, "a.txt"), "content");
        await File.WriteAllTextAsync(Path.Combine(folder, "agent-secret.bin"), "secret");
        var missingPermissions = new BackupPlatform.BackupProviders.FileSystem.FileSystemBackupProvider([new WindowsVssSnapshotProvider()], null);
        var sut = new BackupPlatform.BackupProviders.FileSystem.FileSystemBackupProvider([new WindowsVssSnapshotProvider()], new WindowsFilePermissions());
        var source = new BackupPlatform.BackupProviders.FileSystem.FileSystemBackupSource(folder, ["**"], [], SnapshotKind: SnapshotKind.Vss,
            ExcludedPaths: [Path.Combine(folder, "agent*")]);
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => missingPermissions.CreateBackupAsync(source, staging, null, default));
            var (manifest, _) = await sut.CreateBackupAsync(source, staging, null, default);
            Assert.Equal("a.txt", Assert.Single(manifest.Files).RelativePath);
            Assert.NotNull(Assert.Single(manifest.Files).WindowsAccessControl);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(folder)!, true);
            Directory.Delete(staging, true);
        }
    }

    [WindowsFact]
    public async Task A_sweep_never_touches_a_snapshot_a_live_lease_owns_and_drops_ledger_entries_of_snapshots_that_are_gone()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bp-vss-sweep-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var marker = Path.Combine(SystemRoot, "bp-vss-sweep-marker-" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(marker, "live snapshot");
        try
        {
            var provider = new WindowsVssSnapshotProvider();
            await using var live = await provider.CreateAsync(new SnapshotRequest(SystemRoot, directory, "attempt-4"), default);
            var ledger = Path.Combine(directory, ".bp-vss");
            var gone = Path.Combine(ledger, Guid.NewGuid().ToString("N") + ".owned");
            await File.WriteAllTextAsync(gone, ProtectedLedger.Marker + "\n" + DateTimeOffset.UtcNow.ToString("O"));
            Assert.Equal(0, await provider.SweepLeftoversAsync(directory, default));
            Assert.False(File.Exists(gone));
            Assert.Equal("live snapshot", await File.ReadAllTextAsync(Path.Combine(live.Path, Path.GetFileName(marker))));
            Assert.Single(Directory.GetFiles(ledger));
            await live.DisposeAsync();
            Assert.Empty(Directory.GetFiles(ledger));
        }
        finally { File.Delete(marker); Directory.Delete(directory, true); }
    }

    [WindowsFact]
    public async Task A_ledger_that_other_accounts_can_write_is_refused_and_a_forged_entry_deletes_nothing()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bp-vss-ledger-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var ledger = Path.Combine(directory, ".bp-vss");
            BackupPlatform.Agent.Platform.Windows.Vss.ProtectedLedger.Ensure(ledger);
            BackupPlatform.Agent.Platform.Windows.Vss.ProtectedLedger.Verify(ledger);

            var forged = Path.Combine(ledger, Guid.NewGuid().ToString("N") + ".owned");
            await File.WriteAllTextAsync(forged, "not the marker");
            Assert.False(BackupPlatform.Agent.Platform.Windows.Vss.ProtectedLedger.IsEntry(forged));
            Assert.Equal(0, await new WindowsVssSnapshotProvider().SweepLeftoversAsync(directory, default));
            Assert.True(File.Exists(forged), "an entry without the agent's marker is ignored, not consumed");

            var users = new System.Security.AccessControl.FileSystemAccessRule(new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinUsersSid, null),
                System.Security.AccessControl.FileSystemRights.Write, System.Security.AccessControl.AccessControlType.Allow);
            var security = new DirectoryInfo(ledger).GetAccessControl();
            security.AddAccessRule(users);
            new DirectoryInfo(ledger).SetAccessControl(security);
            Assert.Throws<UnauthorizedAccessException>(() => BackupPlatform.Agent.Platform.Windows.Vss.ProtectedLedger.Verify(ledger));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new WindowsVssSnapshotProvider().SweepLeftoversAsync(directory, default));
        }
        finally { Directory.Delete(directory, true); }
    }

    [WindowsFact]
    public void A_ledger_owned_by_an_untrusted_account_is_refused_even_with_a_clean_ACL()
    {
        var ledger = Path.Combine(Path.GetTempPath(), "bp-vss-owner-" + Guid.NewGuid().ToString("N"));
        try
        {
            BackupPlatform.Agent.Platform.Windows.Vss.ProtectedLedger.Ensure(ledger);
            var security = new DirectoryInfo(ledger).GetAccessControl();
            security.SetOwner(new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid, null));
            try { new DirectoryInfo(ledger).SetAccessControl(security); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException) { return; }
            Assert.Throws<UnauthorizedAccessException>(() => BackupPlatform.Agent.Platform.Windows.Vss.ProtectedLedger.Verify(ledger));
        }
        finally { try { Directory.Delete(ledger, true); } catch (UnauthorizedAccessException) { } }
    }

    [WindowsAdminFact]
    public async Task A_vss_drive_root_with_the_whole_drive_chosen_lists_the_root_and_omits_excluded_entries()
    {
        Assert.True(BackupPlatform.BackupProviders.FileSystem.WindowsBackupAccess.SetEnabled(true));
        var drive = Path.GetPathRoot(Environment.SystemDirectory)!;
        var folder = Path.Combine(drive, "bp1247-vss-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "keep.txt"), "keep");
        await File.WriteAllTextAsync(Path.Combine(folder, "agent-secret.bin"), "secret");
        var staging = Path.Combine(Path.GetTempPath(), "bp-vss-staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var relative = Path.GetRelativePath(drive, folder).Replace('\\', '/');
            var defaults = BackupPlatform.BackupProviders.FileSystem.FileBrowseDefaults.WholeComputer().Values
                .First(root => root.RootDirectory.Equals(drive, StringComparison.OrdinalIgnoreCase)).ExcludedPaths ?? [];
            var source = new BackupPlatform.BackupProviders.FileSystem.FileSystemBackupSource(drive, [relative + "/**"], [],
                SnapshotKind: SnapshotKind.Vss, SnapshotSource: drive,
                ExcludedPaths: [.. defaults, Path.Combine(folder, "agent*")]);
            var sut = new BackupPlatform.BackupProviders.FileSystem.FileSystemBackupProvider(
                [new WindowsVssSnapshotProvider()], new WindowsFilePermissions());
            var (manifest, _) = await sut.CreateBackupAsync(source, staging, null, default);
            Assert.Equal([relative + "/keep.txt"], manifest.Files.Where(entry => !entry.IsDirectory).Select(entry => entry.RelativePath).Order().ToArray());
        }
        finally
        {
            Directory.Delete(folder, true);
            Directory.Delete(staging, true);
        }
    }

    [WindowsAdminFact]
    public async Task A_vss_drive_root_backs_up_a_file_directly_on_the_drive_and_a_chosen_folder()
    {
        Assert.True(BackupPlatform.BackupProviders.FileSystem.WindowsBackupAccess.SetEnabled(true));
        var drive = Path.GetPathRoot(Environment.SystemDirectory)!;
        var rootFile = "bp1247-root-" + Guid.NewGuid().ToString("N") + ".txt";
        var folder = Path.Combine(drive, "bp1247-vss-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(drive, rootFile), "root-file");
        await File.WriteAllTextAsync(Path.Combine(folder, "keep.txt"), "keep");
        await File.WriteAllTextAsync(Path.Combine(folder, "agent-secret.bin"), "secret");
        var staging = Path.Combine(Path.GetTempPath(), "bp-vss-staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var relative = Path.GetRelativePath(drive, folder).Replace('\\', '/');
            var defaults = BackupPlatform.BackupProviders.FileSystem.FileBrowseDefaults.WholeComputer().Values
                .First(root => root.RootDirectory.Equals(drive, StringComparison.OrdinalIgnoreCase)).ExcludedPaths ?? [];
            var source = new BackupPlatform.BackupProviders.FileSystem.FileSystemBackupSource(drive, ["**"], [],
                SelectedPaths: [rootFile, relative], SnapshotKind: SnapshotKind.Vss, SnapshotSource: drive,
                ExcludedPaths: [.. defaults, Path.Combine(folder, "agent*")]);
            var sut = new BackupPlatform.BackupProviders.FileSystem.FileSystemBackupProvider(
                [new WindowsVssSnapshotProvider()], new WindowsFilePermissions());
            var (manifest, _) = await sut.CreateBackupAsync(source, staging, null, default);
            Assert.Equal([rootFile, relative + "/keep.txt"], manifest.Files.Where(entry => !entry.IsDirectory).Select(entry => entry.RelativePath).Order().ToArray());
        }
        finally
        {
            File.Delete(Path.Combine(drive, rootFile));
            Directory.Delete(folder, true);
            Directory.Delete(staging, true);
        }
    }
}
