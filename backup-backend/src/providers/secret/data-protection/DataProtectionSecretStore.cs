using BackupPlatform.SecretProviders.Abstractions;
using Microsoft.AspNetCore.DataProtection;

namespace BackupPlatform.SecretProviders.DataProtection;

public sealed class DataProtectionSecretStore(IDataProtectionProvider protection, ISecretCiphertextRepository repository) : ISecretStore
{
    private const string Purpose = "BackupPlatform.SecretProviders.DataProtection.v1";

    public static string ProtectValue(IDataProtectionProvider protection, SecretReference reference, string value)
    {
        ArgumentNullException.ThrowIfNull(protection);
        ArgumentNullException.ThrowIfNull(reference);
        return protection.CreateProtector(Purpose, reference.Name).Protect(value);
    }

    public static string UnprotectValue(IDataProtectionProvider protection, SecretReference reference, string ciphertext)
    {
        ArgumentNullException.ThrowIfNull(protection);
        ArgumentNullException.ThrowIfNull(reference);
        try
        {
            return protection.CreateProtector(Purpose, reference.Name).Unprotect(ciphertext);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            throw new SecretUndecryptableException();
        }
    }

    public async ValueTask<SecretValue> ResolveAsync(SecretReference reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var ciphertext = await repository.GetAsync(reference.Name, cancellationToken).ConfigureAwait(false) ?? throw new SecretUnavailableException();
        return new SecretValue(UnprotectValue(protection, reference, ciphertext));
    }

    public Task SetAsync(SecretReference reference, SecretValue value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(value);
        return repository.SetAsync(reference.Name, ProtectValue(protection, reference, value.Reveal()), cancellationToken);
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

}
