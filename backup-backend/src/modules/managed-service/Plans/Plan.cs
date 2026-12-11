namespace BackupPlatform.ManagedService.Plans;

public sealed class Plan
{
    public const string LegacyUnlimitedSystemKey = "legacy_unlimited";

    public const int CurrentPolicyConfigurationVersion = 1;

    private Plan()
    {
        Id = null!;
        Name = null!;
        NormalizedName = null!;
    }

    public Plan(PlanId id, string name, long? storageLimitBytes, string? quotaPolicyReference, bool enabled, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(id);
        var (display, normalized) = ManagedServiceValidation.PlanName(name);
        Id = id;
        Name = display;
        NormalizedName = normalized;
        StorageLimitBytes = ManagedServiceValidation.PlanStorageLimit(storageLimitBytes);
        QuotaPolicyReference = ManagedServiceValidation.QuotaPolicyReference(quotaPolicyReference);
        PolicyConfigurationVersion = CurrentPolicyConfigurationVersion;
        Enabled = enabled;
        CreatedAt = now.ToUniversalTime();
        UpdatedAt = CreatedAt;
    }

    public PlanId Id { get; private set; }
    public string Name { get; private set; }
    public string NormalizedName { get; private set; }
    public bool Enabled { get; private set; }
    public long? StorageLimitBytes { get; private set; }
    public string? QuotaPolicyReference { get; private set; }
    public int PolicyConfigurationVersion { get; private set; }
    public bool IsSystem { get; private set; }
    public string? SystemKey { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public bool IsUnlimited => StorageLimitBytes is null;

    public bool Update(string name, long? storageLimitBytes, string? quotaPolicyReference, DateTimeOffset now)
    {
        EnsureMutable();
        var (display, normalized) = ManagedServiceValidation.PlanName(name);
        var limit = ManagedServiceValidation.PlanStorageLimit(storageLimitBytes);
        var reference = ManagedServiceValidation.QuotaPolicyReference(quotaPolicyReference);
        if (string.Equals(Name, display, StringComparison.Ordinal) && StorageLimitBytes == limit
            && string.Equals(QuotaPolicyReference, reference, StringComparison.Ordinal))
        {
            return false;
        }
        Name = display;
        NormalizedName = normalized;
        StorageLimitBytes = limit;
        QuotaPolicyReference = reference;
        UpdatedAt = now.ToUniversalTime();
        return true;
    }

    public bool SetEnabled(bool enabled, DateTimeOffset now)
    {
        EnsureMutable();
        if (Enabled == enabled)
        {
            return false;
        }
        Enabled = enabled;
        UpdatedAt = now.ToUniversalTime();
        return true;
    }

    private void EnsureMutable()
    {
        if (IsSystem)
        {
            throw new InvalidOperationException("System plans are read-only.");
        }
    }
}
