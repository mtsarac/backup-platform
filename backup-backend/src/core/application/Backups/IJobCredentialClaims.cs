namespace BackupPlatform.Application.Backups;

public interface IJobCredentialClaims
{
    Task ClaimAsync(string reference, DateTimeOffset now, CancellationToken cancellationToken);

    Task<bool> IsReferencedAsync(string reference, CancellationToken cancellationToken);

    Task ReleaseAsync(string reference, CancellationToken cancellationToken);

    Task<int> SweepStaleAsync(DateTimeOffset olderThan, int limit, Func<string, CancellationToken, Task> deleteCredential, CancellationToken cancellationToken);
}
