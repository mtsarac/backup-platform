using BackupPlatform.Agent.Platform.Windows.FileSystem;
using BackupPlatform.BackupProviders.FileSystem;

namespace BackupPlatform.Agent.Platform.Windows.Tests;

public sealed class WindowsBackupFileReaderTests
{
    [WindowsFact]
    public void Final_path_of_a_junction_resolves_outside_the_chosen_source()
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
            using var handle = WindowsBackupPaths.OpenBackupHandle(Path.Combine(junction, "secret.txt"));
            var final = WindowsBackupPaths.FinalPath(handle);
            Assert.Equal(Path.GetFullPath(file), final);
            Assert.Throws<IOException>(() => WindowsBackupPaths.RequireWithin(final, chosen));
            WindowsBackupPaths.RequireWithin(final, root);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [WindowsFact]
    public void Drive_root_allows_paths_on_the_same_drive()
    {
        var root = Path.GetPathRoot(Path.GetFullPath("."))!;
        WindowsBackupPaths.RequireWithin(root, root);
        WindowsBackupPaths.RequireWithin(Path.Combine(root, "Windows", "win.ini"), root);
        Assert.Throws<IOException>(() => WindowsBackupPaths.RequireWithin(root + "other\\file.txt", root));
    }

    [WindowsFact]
    public void Whole_computer_excludes_system_folders_but_keeps_program_data_and_agents_own_credentials_hidden()
    {
        var roots = FileBrowseDefaults.WholeComputer();
        var drive = roots.Values.First(root => root.RootDirectory.StartsWith(Path.GetPathRoot(Path.GetFullPath("."))!, StringComparison.OrdinalIgnoreCase));
        var excluded = drive.ExcludedPaths ?? [];
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        Assert.Contains(Path.Combine(drive.RootDirectory, "$Recycle.Bin"), excluded);
        Assert.Contains(Path.Combine(drive.RootDirectory, "System Volume Information"), excluded);
        Assert.Contains(Environment.GetFolderPath(Environment.SpecialFolder.Windows), excluded);
        Assert.DoesNotContain(programData, excluded);
        Assert.Contains(Path.Combine(programData, "BackupAgent"), excluded);
        Assert.Contains(Path.Combine(programData, "BackupAgent.updates"), excluded);
        Assert.Contains(Path.Combine(programData, "BackupAgentData", "staging"), excluded);
        Assert.Contains(Path.Combine(programData, "BackupAgentData", ".bp-vss"), excluded);
    }
}
