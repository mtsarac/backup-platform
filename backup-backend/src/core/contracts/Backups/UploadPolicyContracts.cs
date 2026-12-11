namespace BackupPlatform.Contracts.Backups;

public sealed record UploadPolicyRequest
{
    public Guid LeaseToken { get; init; }
    public bool Release { get; init; }

    public bool Observe { get; init; }

    public Guid UploadId { get; init; }
}

public sealed record UploadPolicyResponse
{
    public long? JobBytesPerSecond { get; init; }
    public long? AgentBytesPerSecond { get; init; }
    public long? TenantShareBytesPerSecond { get; init; }

    public bool PauseRequested { get; init; }

    public long? MinimumBytesPerSecond { get; init; }

    public int RefreshAfterSeconds { get; init; } = 15;

    public int ValidForSeconds { get; init; } = 10;

    public long? EffectiveBytesPerSecond => MostRestrictive(JobBytesPerSecond, AgentBytesPerSecond, TenantShareBytesPerSecond);

    public static readonly TimeSpan MaximumDeadlineAllowance = TimeSpan.FromHours(24);

    public static TimeSpan DeadlineAllowance(long sizeBytes, long? minimumBytesPerSecond) =>
        minimumBytesPerSecond is > 0 && sizeBytes > 0
            ? TimeSpan.FromSeconds(Math.Min(sizeBytes / (double)minimumBytesPerSecond.Value, MaximumDeadlineAllowance.TotalSeconds))
            : TimeSpan.Zero;

    private static long? MostRestrictive(params long?[] limits)
    {
        long? result = null;
        foreach (var limit in limits)
            if (limit is { } value && (result is null || value < result)) result = value;
        return result;
    }
}
