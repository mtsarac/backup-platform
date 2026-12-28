using System.IO.Compression;
using System.Security.AccessControl;
using BackupPlatform.Agent.Platform.Windows.Vss;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.SnapshotProviders.Abstractions;
using System.Text.Json;
using BackupPlatform.BackupProviders.FileSystem;

namespace BackupPlatform.Agent.Platform.Windows.Tests;

public sealed class WindowsBackupPrivilegeTests
{
    private static FileSystemBackupProvider Provider() => new([], new WindowsFilePermissions());

    private static void DenyCurrentUser(string path, bool directory)
    {
        var sid = Acl.CurrentUser();
        var inheritance = directory ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit : InheritanceFlags.None;
        if (directory)
        {
            var info = new DirectoryInfo(path);
            var security = info.GetAccessControl(AccessControlSections.Access);
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Deny));
            security.AddAccessRule(new FileSystemAccessRule(Acl.System, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
            info.SetAccessControl(security);
        }
        else
        {
            var info = new FileInfo(path);
            var security = info.GetAccessControl(AccessControlSections.Access);
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Deny));
            security.AddAccessRule(new FileSystemAccessRule(Acl.System, FileSystemRights.FullControl, AccessControlType.Allow));
            info.SetAccessControl(security);
        }
    }

    private static void ResetAcl(string path) => Assert.Equal(0, Processes.Run("icacls.exe", [path, "/reset"]).ExitCode);

    [WindowsAdminFact]
    public async Task A_denied_file_and_folder_are_backed_up_with_the_privilege_on()
    {
        Assert.True(WindowsBackupAccess.SetEnabled(true));
        using var dir = new TestDirectory();
        using var staging = new TestDirectory();
        var deniedFile = Path.Combine(dir.Root, "denied.txt");
        var deniedFolder = dir.CreateDirectory("denied");
        var nested = Path.Combine(deniedFolder, "inner.txt");
        File.WriteAllText(deniedFile, "secret-file");
        File.WriteAllText(nested, "secret-folder");
        DenyCurrentUser(deniedFile, false);
        DenyCurrentUser(deniedFolder, true);
        try
        {
            var (manifest, _) = await Provider().CreateBackupAsync(new FileSystemBackupSource(dir.Root, ["**"], []), staging.Root, null, default);
            Assert.Contains(manifest.Files, entry => entry.RelativePath == "denied.txt");
            Assert.Contains(manifest.Files, entry => entry.RelativePath == "denied/inner.txt");
            Assert.Empty(manifest.Skipped ?? []);
        }
        finally
        {
            ResetAcl(deniedFolder);
            ResetAcl(deniedFile);
        }
    }

    [WindowsAdminFact]
    public async Task A_denied_file_and_folder_are_listed_as_left_out_without_the_privilege()
    {
        Assert.True(WindowsBackupAccess.SetEnabled(false));
        using var dir = new TestDirectory();
        using var staging = new TestDirectory();
        File.WriteAllText(Path.Combine(dir.Root, "keep1.txt"), "keep");
        File.WriteAllText(Path.Combine(dir.Root, "keep2.txt"), "keep");
        var deniedFile = Path.Combine(dir.Root, "denied.txt");
        var deniedFolder = dir.CreateDirectory("denied");
        File.WriteAllText(deniedFile, "secret-file");
        File.WriteAllText(Path.Combine(deniedFolder, "inner.txt"), "secret-folder");
        DenyCurrentUser(deniedFile, false);
        DenyCurrentUser(deniedFolder, true);
        try
        {
            var (manifest, _) = await Provider().CreateBackupAsync(new FileSystemBackupSource(dir.Root, ["**"], []), staging.Root, null, default);
            Assert.Equal(["keep1.txt", "keep2.txt"], manifest.Files.Select(entry => entry.RelativePath).Order().ToArray());
            Assert.Contains(manifest.Skipped ?? [], entry => entry.RelativePath == "denied.txt" && entry.Reason == "AccessDenied");
            Assert.Contains(manifest.Skipped ?? [], entry => entry.RelativePath == "denied" && entry.Reason == "FolderAccessDenied");
        }
        finally
        {
            WindowsBackupAccess.SetEnabled(true);
            ResetAcl(deniedFolder);
            ResetAcl(deniedFile);
        }
    }

    [WindowsAdminFact]
    public async Task A_junction_swapped_in_for_a_folder_leaks_nothing_from_outside_the_source()
    {
        Assert.True(WindowsBackupAccess.SetEnabled(true));
        using var dir = new TestDirectory();
        using var outside = new TestDirectory();
        using var staging = new TestDirectory();
        File.WriteAllText(Path.Combine(outside.Root, "secret.txt"), "outside");
        var chosen = dir.CreateDirectory("chosen");
        Directory.Delete(chosen);
        Links.Junction(chosen, outside.Root);
        var (manifest, _) = await Provider().CreateBackupAsync(new FileSystemBackupSource(dir.Root, ["**"], []), staging.Root, null, default);
        Assert.DoesNotContain(manifest.Files, entry => entry.RelativePath.Contains("secret.txt", StringComparison.Ordinal));
        Assert.DoesNotContain(manifest.Files, entry => entry.IsSymlink);
    }

    [WindowsAdminFact]
    public async Task A_denied_agent_folder_is_never_in_the_archive()
    {
        Assert.True(WindowsBackupAccess.SetEnabled(true));
        using var dir = new TestDirectory();
        using var staging = new TestDirectory();
        var agentFolder = dir.CreateDirectory("BackupAgentData");
        File.WriteAllText(Path.Combine(agentFolder, "agent-identity.bin"), "secret");
        File.WriteAllText(Path.Combine(dir.Root, "keep.txt"), "keep");
        DenyCurrentUser(agentFolder, true);
        try
        {
            var source = new FileSystemBackupSource(dir.Root, ["**"], [], ExcludedPaths: [Path.Combine(dir.Root, "BackupAgent*")]);
            var (manifest, _) = await Provider().CreateBackupAsync(source, staging.Root, null, default);
            Assert.Equal("keep.txt", Assert.Single(manifest.Files).RelativePath);
            Assert.DoesNotContain(manifest.Skipped ?? [], entry => entry.RelativePath.StartsWith("BackupAgentData", StringComparison.Ordinal));
        }
        finally { ResetAcl(agentFolder); }
        foreach (var path in new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BackupAgent"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BackupAgentData", "staging")
        })
            Assert.True(new FileSourcePolicy(FileBrowseDefaults.WindowsExcluded()).IsTextExcluded(path));
    }

    [WindowsAdminFact]
    public async Task Linux_names_with_colon_or_backslash_are_refused_before_writing_and_emoji_names_work()
    {
        using var dir = new TestDirectory();
        using var staging = new TestDirectory();
        File.WriteAllText(Path.Combine(dir.Root, "😀.txt"), "emoji");
        var (_, archivePath) = await Provider().CreateBackupAsync(new FileSystemBackupSource(dir.Root, ["**"], []), staging.Root, null, default);
        var invalidName = "bad:name\\file.txt";
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Update))
        {
            var entry = archive.GetEntry("manifest.json")!;
            FileBackupManifest manifest;
            using (var stream = entry.Open()) manifest = JsonSerializer.Deserialize<FileBackupManifest>(stream)!;
            entry.Delete();
            using (var content = archive.CreateEntry("content/" + invalidName).Open()) { }
            using var output = archive.CreateEntry("manifest.json").Open();
            JsonSerializer.Serialize(output, manifest with
            {
                Files = [.. manifest.Files, new(invalidName, 0, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", DateTimeOffset.UnixEpoch)]
            });
        }
        var target = dir.CreateDirectory("restore");
        await Assert.ThrowsAsync<FileAccessFailureException>(() => Provider().RestoreAsync(archivePath, target, false, null, null, default));
        Assert.Empty(Directory.GetFileSystemEntries(target));
        await Provider().RestoreAsync(archivePath, target, false, ["😀.txt"], null, default);
        Assert.Equal("emoji", File.ReadAllText(Path.Combine(target, "😀.txt")));
    }

    [WindowsAdminFact]
    public async Task A_path_longer_than_260_characters_is_backed_up()
    {
        Assert.True(WindowsBackupAccess.SetEnabled(true));
        using var dir = new TestDirectory();
        using var staging = new TestDirectory();
        var current = dir.Root;
        while (current.Length < 280) current = Path.Combine(current, new string('a', 40));
        Directory.CreateDirectory(current);
        var file = Path.Combine(current, "deep.txt");
        Assert.True(file.Length > 260);
        File.WriteAllText(file, "deep");
        var (manifest, _) = await Provider().CreateBackupAsync(new FileSystemBackupSource(dir.Root, ["**"], []), staging.Root, null, default);
        Assert.Contains(manifest.Files, entry => entry.RelativePath.EndsWith("/deep.txt", StringComparison.Ordinal) && !entry.IsDirectory);
        Assert.Empty(manifest.Skipped ?? []);
    }

    [WindowsAdminFact]
    public async Task A_file_held_open_by_another_handle_is_listed_as_locked()
    {
        Assert.True(WindowsBackupAccess.SetEnabled(true));
        using var dir = new TestDirectory();
        using var staging = new TestDirectory();
        var file = Path.Combine(dir.Root, "locked.txt");
        File.WriteAllText(file, "locked");
        await File.WriteAllTextAsync(Path.Combine(dir.Root, "keep.txt"), "keep");
        using var holder = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var error = await Assert.ThrowsAsync<IOException>(() => Task.Run(() => { _ = WindowsBackupAccess.OpenForBackupRead(file); }));
        Assert.Equal(unchecked((int)0x80070020), error.HResult);
        var (manifest, _) = await Provider().CreateBackupAsync(new FileSystemBackupSource(dir.Root, ["**"], []), staging.Root, null, default);
        Assert.Equal("keep.txt", Assert.Single(manifest.Files).RelativePath);
        Assert.Contains(manifest.Skipped ?? [], entry => entry.RelativePath == "locked.txt" && entry.Reason == "Locked");
    }
}
