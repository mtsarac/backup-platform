namespace BackupPlatform.ManagedService.Quota;

public sealed class QuotaPolicy
{
    public const string DefaultKey = "default";
    public static readonly QuotaPolicyId DefaultId = new(Guid.Parse("14e8fce9-11ed-47a9-aa04-b6ead7a8cd3d"));
    public const int DefaultWarningThresholdPercent = 80;
    public const int DefaultCriticalThresholdPercent = 90;

    private QuotaPolicy()
    {
        Id = null!;
        Key = null!;
        Name = null!;
        NormalizedName = null!;
        IncludedStorageScopes = null!;
    }

    public QuotaPolicy(
        QuotaPolicyId id, string key, string name, QuotaAccountingMode accountingMode, QuotaScopeRule includedStorageScopes,
        QuotaEnforcementMode enforcementMode, int warningThresholdPercent, int criticalThresholdPercent, bool enabled, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(id);
        Id = id;
        Key = ManagedServiceValidation.QuotaPolicyReference(key, "key") ?? throw new InvalidManagedServiceRequestException("key", "required");
        var (display, normalized) = ManagedServiceValidation.PolicyName(name);
        Name = display;
        NormalizedName = normalized;
        AccountingMode = Defined(accountingMode, "accountingMode");
        IncludedStorageScopes = includedStorageScopes ?? throw new InvalidManagedServiceRequestException(QuotaScopeRule.Field, "required");
        EnforcementMode = Defined(enforcementMode, "enforcementMode");
        (WarningThresholdPercent, CriticalThresholdPercent) = Thresholds(warningThresholdPercent, criticalThresholdPercent);
        Enabled = enabled;
        Version = 1;
        CreatedAt = now.ToUniversalTime();
        UpdatedAt = CreatedAt;
    }

    public QuotaPolicyId Id { get; private set; }
    public string Key { get; private set; }
    public string Name { get; private set; }
    public string NormalizedName { get; private set; }
    public int Version { get; private set; }
    public QuotaAccountingMode AccountingMode { get; private set; }
    public QuotaScopeRule IncludedStorageScopes { get; private set; }
    public QuotaEnforcementMode EnforcementMode { get; private set; }
    public int WarningThresholdPercent { get; private set; }
    public int CriticalThresholdPercent { get; private set; }
    public bool Enabled { get; private set; }
    public bool IsDefault { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public bool PackageEnforced { get; private set; }

    public QuotaPolicy ForPackage(bool finite)
    {
        if (!finite) return this;
        var effective = (QuotaPolicy)MemberwiseClone();
        effective.IncludedStorageScopes = QuotaScopeRule.All;
        effective.EnforcementMode = QuotaEnforcementMode.BlockNewBackups;
        effective.PackageEnforced = true;
        return effective;
    }

    public bool Update(
        string name, QuotaAccountingMode accountingMode, QuotaScopeRule includedStorageScopes, QuotaEnforcementMode enforcementMode,
        int warningThresholdPercent, int criticalThresholdPercent, bool enabled, DateTimeOffset now)
    {
        var (display, normalized) = ManagedServiceValidation.PolicyName(name);
        Defined(accountingMode, "accountingMode");
        Defined(enforcementMode, "enforcementMode");
        ArgumentNullException.ThrowIfNull(includedStorageScopes);
        var (warning, critical) = Thresholds(warningThresholdPercent, criticalThresholdPercent);
        if (IsDefault && !enabled)
        {
            throw new InvalidManagedServiceRequestException("enabled", "default_policy_required");
        }
        if (string.Equals(Name, display, StringComparison.Ordinal) && AccountingMode == accountingMode && IncludedStorageScopes.Equals(includedStorageScopes)
            && EnforcementMode == enforcementMode && WarningThresholdPercent == warning && CriticalThresholdPercent == critical && Enabled == enabled)
        {
            return false;
        }
        Name = display;
        NormalizedName = normalized;
        AccountingMode = accountingMode;
        IncludedStorageScopes = includedStorageScopes;
        EnforcementMode = enforcementMode;
        WarningThresholdPercent = warning;
        CriticalThresholdPercent = critical;
        Enabled = enabled;
        Version = checked(Version + 1);
        UpdatedAt = now.ToUniversalTime();
        return true;
    }

    public static (int Warning, int Critical) Thresholds(int warning, int critical)
    {
        if (warning is < 1 or > 99)
        {
            throw new InvalidManagedServiceRequestException("warningThresholdPercent", "out_of_range");
        }
        if (critical is < 2 or > 100 || critical <= warning)
        {
            throw new InvalidManagedServiceRequestException("criticalThresholdPercent", "out_of_range");
        }
        return (warning, critical);
    }

    private static T Defined<T>(T value, string field) where T : struct, Enum =>
        Enum.IsDefined(value) ? value : throw new InvalidManagedServiceRequestException(field, "invalid_value");
}
