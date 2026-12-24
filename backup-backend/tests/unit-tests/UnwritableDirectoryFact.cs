namespace BackupPlatform.UnitTests;

public sealed class UnwritableDirectoryFactAttribute : FactAttribute
{
    public UnwritableDirectoryFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "Requires Linux.";
            return;
        }
        var probe = Directory.CreateTempSubdirectory("unwritable-probe-");
        try
        {
            File.SetUnixFileMode(probe.FullName, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                File.WriteAllText(Path.Combine(probe.FullName, "probe"), "x");
            }
            catch (UnauthorizedAccessException)
            {
                return;
            }
            Skip = "SKIPPED, NOT PASSED: this account can write into a directory without write permission (for example root), so a write denial cannot be simulated.";
        }
        finally
        {
            File.SetUnixFileMode(probe.FullName, (UnixFileMode)0b111_111_111);
            probe.Delete(recursive: true);
        }
    }
}
