namespace BackupPlatform.Application.Backups;

public sealed class JobVersionConflictException : Exception
{
    public JobVersionConflictException() : base("The job changed while you were editing it.") { }
}

public static class BackupVersion
{
    public static uint? Parse(string? value) => uint.TryParse(value, out var version) ? version : null;

    public static void EnsureMatches(uint expected, uint current)
    {
        if (expected != current) throw new JobVersionConflictException();
    }
}
