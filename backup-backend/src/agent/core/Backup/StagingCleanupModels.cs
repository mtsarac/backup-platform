namespace BackupPlatform.Agent.Core.Backup;

public sealed record StagingCleanupOptions
{
    public static readonly TimeSpan DefaultMinimumAge = TimeSpan.FromHours(12);
    public static readonly TimeSpan DefaultScanInterval = TimeSpan.FromHours(1);

    public bool Enabled { get; init; } = true;

    public TimeSpan MinimumAge { get; init; } = DefaultMinimumAge;

    public TimeSpan ScanInterval { get; init; } = DefaultScanInterval;
}

public static class StagingCleanupReasons
{
    public const string ListAccessDenied = "list-access-denied";
    public const string ListFailed = "list-failed";
    public const string DeleteAccessDenied = "delete-access-denied";
    public const string DeleteFailed = "delete-failed";
    public const string AbortFailed = "abort-failed";
}

public sealed record StagingCleanupFailure(string Reason, int Count);

public sealed record StagingCleanupReport(
    int Scanned,
    int Deleted,
    int KeptYoung,
    int KeptInUse,
    int Unrecognized,
    int Failed,
    IReadOnlyList<StagingCleanupFailure> Failures,
    IReadOnlyList<string> DeletedNames)
{
    public static StagingCleanupReport Empty { get; } = new(0, 0, 0, 0, 0, 0, [], []);
}
