using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Backups;

public sealed class BackupExecutionOptions
{
    public const int DefaultGlobalMaxConcurrentBackups = 20;
    public const int DefaultTenantMaxConcurrentBackups = 5;
    public const int DefaultAgentMaxConcurrentBackups = 1;

    public int GlobalMaxConcurrentBackups { get; init; } = DefaultGlobalMaxConcurrentBackups;

    public int TenantMaxConcurrentBackups { get; init; } = DefaultTenantMaxConcurrentBackups;

    public Dictionary<string, int> TenantOverrides { get; init; } = [];

    public int AgentMaxConcurrentBackups { get; init; } = DefaultAgentMaxConcurrentBackups;

    public TimeSpan RetryScanInterval { get; init; } = TimeSpan.FromSeconds(5);

    public int RetryScanBatchSize { get; init; } = 50;

    public int TenantLimit(TenantId tenantId)
    {
        foreach (var (key, limit) in TenantOverrides)
            if (Guid.TryParse(key, out var parsed) && parsed == tenantId.Value) return limit;
        return TenantMaxConcurrentBackups;
    }

    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (GlobalMaxConcurrentBackups < 1) problems.Add("GlobalMaxConcurrentBackups must be at least 1.");
        if (TenantMaxConcurrentBackups < 1) problems.Add("TenantMaxConcurrentBackups must be at least 1.");
        if (AgentMaxConcurrentBackups < 1) problems.Add("AgentMaxConcurrentBackups must be at least 1.");
        if (RetryScanInterval < TimeSpan.FromSeconds(1)) problems.Add("RetryScanInterval must be at least one second.");
        if (RetryScanBatchSize < 1) problems.Add("RetryScanBatchSize must be at least 1.");
        foreach (var (key, limit) in TenantOverrides)
        {
            if (!Guid.TryParse(key, out _)) problems.Add($"TenantOverrides key '{key}' is not a tenant id.");
            if (limit < 1) problems.Add($"TenantOverrides limit for '{key}' must be at least 1.");
        }
        return problems;
    }

    public void ThrowIfInvalid()
    {
        var problems = Validate();
        if (problems.Count != 0) throw new InvalidOperationException("Invalid backup execution options: " + string.Join(" ", problems));
    }
}
