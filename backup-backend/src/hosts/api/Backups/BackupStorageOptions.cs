using BackupPlatform.StorageProviders.Central;
using BackupPlatform.StorageProviders.Local;

namespace BackupPlatform.Api.Backups;

public sealed class BackupStorageOptions
{
    public BackupCentralStorageSettings? Central { get; set; }

    public BackupLocalStorageSettings? Local { get; set; }

    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (Local?.RootDirectory is { } localRoot && !Accepts(() => new LocalStorageOptions(localRoot)))
            problems.Add("Backups:Storage:Local:RootDirectory must be an absolute path.");
        if (Central is { } central)
        {
            var root = central.RootDirectory;
            var hasRoot = !string.IsNullOrWhiteSpace(root);
            if (central.TenantScopes.Count != 0 && !hasRoot)
                problems.Add("Backups:Storage:Central:RootDirectory is required when Backups:Storage:Central:TenantScopes is configured.");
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
                if (!hasRoot) continue;
                var text = scope ?? string.Empty;
                if (!Accepts(() => new CentralStorageOptions(root!, text)))
                    problems.Add("Backups:Storage:Central:TenantScopes has a scope that is not one lowercase storage key segment, or the root directory is not absolute.");
                else if (!scopes.Add(text)) problems.Add("Backups:Storage:Central:TenantScopes gives the same scope to more than one tenant.");
                else if (central.AllTenants && Guid.TryParseExact(text, "N", out var named) && named != tenant)
                    problems.Add("Backups:Storage:Central:TenantScopes gives a tenant the scope another tenant gets from AllTenants.");
            }
            if (central.TenantScopes.Count == 0 && hasRoot && !Accepts(() => new CentralStorageOptions(root!, "scope")))
                problems.Add("Backups:Storage:Central:RootDirectory must be an absolute path.");
            if (central.AllTenants && !hasRoot)
                problems.Add("Backups:Storage:Central:AllTenants needs Backups:Storage:Central:RootDirectory.");
            if (central.RequireMount && !OperatingSystem.IsLinux())
                problems.Add("Backups:Storage:Central:RequireMount is supported on Linux only.");
            if (central.RequireMount && !hasRoot)
                problems.Add("Backups:Storage:Central:RequireMount needs Backups:Storage:Central:RootDirectory.");
            var hostFile = central.HostMountInfoPath;
            var hostPoint = central.HostMountPoint;
            if (!central.RequireMount && (hostFile is not null || hostPoint is not null))
                problems.Add("Backups:Storage:Central:HostMountInfoPath and HostMountPoint need RequireMount.");
            if ((hostFile is null) != (hostPoint is null))
                problems.Add("Backups:Storage:Central:HostMountInfoPath and HostMountPoint are given together or not at all.");
            if ((hostFile is not null && !Path.IsPathRooted(hostFile)) || (hostPoint is not null && !Path.IsPathRooted(hostPoint)))
                problems.Add("Backups:Storage:Central:HostMountInfoPath and HostMountPoint must be absolute paths.");
            if (central.ReservedFreeBytes is <= 0)
                problems.Add("Backups:Storage:Central:ReservedFreeBytes must be positive.");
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
    public const double DefaultReservedFreeRatio = 0.05;

    public string? RootDirectory { get; set; }

    public long? ReservedFreeBytes { get; set; }

    public static long ResolveDefaultReservedFreeBytes(long totalBytes) =>
        totalBytes <= 0 ? 0 : Math.Max(1L, (long)Math.Ceiling(totalBytes * DefaultReservedFreeRatio));

    public long ResolveReservedFreeBytes(long totalBytes) =>
        ReservedFreeBytes ?? ResolveDefaultReservedFreeBytes(totalBytes);

    public bool RequireMount { get; set; }

    public string? HostMountInfoPath { get; set; }

    public string? HostMountPoint { get; set; }

    public CentralMountGuard? CreateGuard() =>
        RequireMount && RootDirectory is { } root ? new CentralMountGuard(root, HostMountInfoPath, HostMountPoint) : null;

    public Dictionary<string, string> TenantScopes { get; set; } = new();

    public bool AllTenants { get; set; }

    public string? ScopeFor(Guid tenant) =>
        TenantScopes.FirstOrDefault(entry => Guid.TryParse(entry.Key, out var key) && key == tenant).Value
        ?? (AllTenants && !string.IsNullOrWhiteSpace(RootDirectory) ? tenant.ToString("N") : null);
}

public sealed class BackupLocalStorageSettings
{
    public string? RootDirectory { get; set; }
}
