using BackupPlatform.Domain.Backups;

namespace BackupPlatform.Domain.Restores;

public sealed record RestoreTarget(string Host, int? Port, bool IntegratedSecurity, string? DatabaseCredentialReference, bool Encrypt, bool TrustServerCertificate)
{
    public RestoreTarget Validate()
    {
        BackupGuard.Text(Host, 255);
        if (Port is < 1 or > 65535) throw new ArgumentException("Invalid database port.");
        if (IntegratedSecurity ? DatabaseCredentialReference is not null : DatabaseCredentialReference is null)
            throw new ArgumentException("Authentication requires either integrated security or a credential reference.");
        if (DatabaseCredentialReference is not null)
        {
            BackupGuard.Reference(DatabaseCredentialReference);
            if (DatabaseCredentialReference.Length > 64) throw new ArgumentException("Invalid configuration reference.");
        }
        return this;
    }
}

public sealed record RestoreOptions(bool TerminateActiveConnections = false, bool VerifyChecksum = true, bool VerifyBackup = true)
{
    public static RestoreOptions Default { get; } = new();
    public FileRestorePolicy? Files { get; init; }
}

public sealed record FileRestorePolicy
{
    public IReadOnlyList<string>? Paths { get; init; }
    public string RelativeDirectory { get; init; } = "";

    public FileRestorePolicy Validate()
    {
        if (Paths is { Count: 0 or > 256 } || RelativeDirectory is null) throw new ArgumentException("Invalid file restore selection.");
        if (RelativeDirectory.Length > 0) ValidatePath(RelativeDirectory);
        foreach (var path in Paths ?? []) ValidatePath(path);
        return this;
    }

    private static void ValidatePath(string path)
    {
        if (path == ".") return;
        if (string.IsNullOrWhiteSpace(path) || path.Length > 1024 || path.StartsWith('/') || path.Any(char.IsControl)
            || path.Split('/').Any(part => part is "" or "." or "..")) throw new ArgumentException("File restore paths must be confined relative forward-slash paths.");
    }

    public bool Equals(FileRestorePolicy? other) => other is not null && RelativeDirectory == other.RelativeDirectory
        && (Paths is null ? other.Paths is null : other.Paths is not null && Paths.SequenceEqual(other.Paths));
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(RelativeDirectory);
        if (Paths is not null) foreach (var path in Paths) hash.Add(path);
        return hash.ToHashCode();
    }
}
