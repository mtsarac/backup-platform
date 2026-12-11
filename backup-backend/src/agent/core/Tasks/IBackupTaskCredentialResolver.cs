using BackupPlatform.BackupProviders.Abstractions.Database;

namespace BackupPlatform.Agent.Core.Tasks;

public interface IBackupTaskCredentialResolver
{
    ValueTask<DatabaseCredential> ResolveAsync(string reference, CancellationToken cancellationToken);
}
