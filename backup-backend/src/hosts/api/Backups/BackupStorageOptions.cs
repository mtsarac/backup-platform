using BackupPlatform.StorageProviders.Central;
using BackupPlatform.StorageProviders.Local;

namespace BackupPlatform.Api.Backups;

public sealed class BackupStorageOptions
{
    public BackupCentralStorageSettings? Central { get; set; } = new();

    public BackupLocalStorageSettings? Local { get; set; }

    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (Local?.RootDirectory is { } localRoot && !Accepts(() => new LocalStorageOptions(localRoot)))
            problems.Add("Backups:Storage:Local:RootDirectory must be an absolute path.");
        if (Central is { } central)
        {
            var probeRoot = Path.GetTempPath();
            var tenants = new HashSet<Guid>();
            var scopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (tenantKey, scope) in central.TenantScopes)
            {
                if (!Guid.TryParse(tenantKey, out var tenant) || tenant == Guid.Empty)
                {
                    problems.Add("Backups:Storage:Central:TenantScopes has a key that is not a tenant id.");
                    continue;
                }
                if (!tenants.Add(tenant)) problems.Add("Backups:Storage:Central:TenantScopes names the same tenant more than once.");
                var text = scope ?? string.Empty;
                if (!Accepts(() => new CentralStorageOptions(probeRoot, text)))
                    problems.Add("Backups:Storage:Central:TenantScopes has a scope that is not one lowercase storage key segment.");
                else if (!scopes.Add(text)) problems.Add("Backups:Storage:Central:TenantScopes gives the same scope to more than one tenant.");
                else if (central.AllTenants && Guid.TryParseExact(text, "N", out var named) && named != tenant)
                    problems.Add("Backups:Storage:Central:TenantScopes gives a tenant the scope another tenant gets from AllTenants.");
            }
        }
        return problems;
    }

    public void ThrowIfInvalid()
    {
        var problems = Validate();
        if (problems.Count != 0) throw new InvalidOperationException("Invalid backup storage options: " + string.Join(" ", problems));
    }

    private static bool Accepts(Action construct)
    {
        try { construct(); return true; }
        catch (ArgumentException) { return false; }
    }
}

public sealed class BackupCentralStorageSettings
{
    public Dictionary<string, string> TenantScopes { get; set; } = new();

    public bool AllTenants { get; set; } = true;

    public string? ScopeFor(Guid tenant) =>
        TenantScopes.FirstOrDefault(entry => Guid.TryParse(entry.Key, out var key) && key == tenant).Value
        ?? (AllTenants ? tenant.ToString("N") : null);
}

public sealed class BackupLocalStorageSettings
{
    public string? RootDirectory { get; set; }
}
