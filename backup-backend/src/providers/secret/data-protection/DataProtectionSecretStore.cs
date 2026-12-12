using BackupPlatform.SecretProviders.Abstractions;
using Microsoft.AspNetCore.DataProtection;

namespace BackupPlatform.SecretProviders.DataProtection;

public sealed class DataProtectionSecretStore(IDataProtectionProvider protection, ISecretCiphertextRepository repository) : ISecretStore
{
    private const string Purpose = "BackupPlatform.SecretProviders.DataProtection.v1";

    public async ValueTask<SecretValue> ResolveAsync(SecretReference reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var ciphertext = await repository.GetAsync(reference.Name, cancellationToken).ConfigureAwait(false) ?? throw new SecretUnavailableException();
        try
        {
            return new SecretValue(Protector(reference).Unprotect(ciphertext));
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            throw new SecretUndecryptableException();
        }
    }

    public Task SetAsync(SecretReference reference, SecretValue value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(value);
        return repository.SetAsync(reference.Name, Protector(reference).Protect(value.Reveal()), cancellationToken);
    }

    public Task<bool> DeleteAsync(SecretReference reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return repository.DeleteAsync(reference.Name, cancellationToken);
    }

    public Task<bool> DestroyAsync(SecretReference reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return repository.DestroyAsync(reference.Name, cancellationToken);
    }

    public async Task<bool> ExistsAsync(SecretReference reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return await repository.GetAsync(reference.Name, cancellationToken).ConfigureAwait(false) is not null;
    }

    private IDataProtector Protector(SecretReference reference) => protection.CreateProtector(Purpose, reference.Name);
}
