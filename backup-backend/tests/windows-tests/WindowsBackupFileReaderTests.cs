using BackupPlatform.BackupProviders.FileSystem;

namespace BackupPlatform.Agent.Platform.Windows.Tests;

public sealed class WindowsBackupFileReaderTests
{
    [WindowsFact]
    public void Handle_based_read_refuses_a_junction_that_leaves_the_expected_path()
    {
        var root = Path.Combine(Path.GetTempPath(), "bp-win-reader-" + Guid.NewGuid().ToString("N"));
        var outside = Path.Combine(root, "outside");
        var chosen = Path.Combine(root, "chosen");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(chosen);
        var file = Path.Combine(outside, "secret.txt");
        var junction = Path.Combine(chosen, "escape");
        File.WriteAllText(file, "secret");
        Directory.CreateSymbolicLink(junction, outside);
        try
        {
            var policy = new FileSourcePolicy(null);
            Assert.Throws<IOException>(() => policy.OpenRead(Path.Combine(junction, "secret.txt")));
            var (stream, stat) = policy.OpenRead(file);
            using (stream) Assert.Equal(6, stat.SizeBytes);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [WindowsFact]
    public void Drive_root_allows_paths_on_the_same_drive_but_not_UNC_or_sibling_prefixes()
    {
        var root = Path.GetPathRoot(Path.GetFullPath("."))!;
        var policy = new FileSourcePolicy(null);
        Assert.True(policy.IsAllowed(Path.Combine(root, "Windows", "win.ini")));
        Assert.Null(FileSourceBrowser.ResolveAllowed(FileBrowseDefaults.WholeComputer(), @"\\server\share\file.txt"));
        Assert.False(new FileSourcePolicy([Path.Combine(root, "source")]).IsTextExcluded(Path.Combine(root, "source2", "file.txt")));
        Assert.True(new FileSourcePolicy([Path.Combine(root, "source")]).IsTextExcluded(Path.Combine(root, "source", "file.txt")));
    }

    [WindowsFact]
    public void Whole_computer_excludes_system_and_agent_folders_but_keeps_user_folders()
    {
        var roots = FileBrowseDefaults.WholeComputer();
        var drive = roots.Values.First(root => root.RootDirectory.StartsWith(Path.GetPathRoot(Path.GetFullPath("."))!, StringComparison.OrdinalIgnoreCase));
        var excluded = drive.ExcludedPaths ?? [];
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var policy = new FileSourcePolicy(excluded);
        Assert.True(policy.IsTextExcluded(Path.Combine(drive.RootDirectory, "$Recycle.Bin")));
        Assert.True(policy.IsTextExcluded(Path.Combine(drive.RootDirectory, "System Volume Information")));
        Assert.True(policy.IsTextExcluded(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
        Assert.True(policy.IsTextExcluded(programData));
        Assert.False(policy.IsTextExcluded(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents")));
        Assert.True(policy.IsTextExcluded(Path.Combine(programData, "BackupAgent")));
        Assert.True(policy.IsTextExcluded(Path.Combine(programData, "BackupAgent-tenant")));
        Assert.True(policy.IsTextExcluded(Path.Combine(programData, "BackupAgentData", "staging")));
        Assert.True(policy.IsTextExcluded(Path.Combine(programData, "BackupAgentData", ".bp-vss")));
    }

    [WindowsFact]
    public void Restore_targets_refuse_agent_programs_and_keys_but_allow_the_ready_folders()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        Assert.True(FileBrowseDefaults.IsForbiddenTarget(Path.Combine(programFiles, "BackupAgent", "BackupPlatform.Agent.Host.exe")));
        Assert.True(FileBrowseDefaults.IsForbiddenTarget(Path.Combine(programFiles, "BackupAgent-tenant", "BackupPlatform.Agent.Host.exe")));
        Assert.True(FileBrowseDefaults.IsForbiddenTarget(Path.Combine(programData, "BackupAgent", "agent-identity.bin")));
        Assert.True(FileBrowseDefaults.IsForbiddenTarget(Path.Combine(programData, "BackupAgentData", "staging", "x.zip")));
        Assert.True(FileBrowseDefaults.IsForbiddenTarget(Path.Combine(programData, "BackupAgentData", ".bp-vss", "x.owned")));
        Assert.False(FileBrowseDefaults.IsForbiddenTarget(Path.Combine(programData, "BackupAgentData", "restored", "x.txt")));
        Assert.False(FileBrowseDefaults.IsForbiddenTarget(Path.Combine(programData, "BackupAgentData", "storage", "x.txt")));
    }

    [WindowsAdminFact]
    public async Task A_child_process_started_under_backup_privilege_gets_no_additional_privilege()
    {
        string State() => Processes.Run("whoami.exe", ["/priv"]).Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.Contains("SeBackupPrivilege", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault() ?? "absent";
        var before = State();
        var inside = await FileSourcePolicy.WithBackupPrivilegeAsync(() => Task.FromResult(State()));
        Assert.Equal(before, inside);
    }
}
