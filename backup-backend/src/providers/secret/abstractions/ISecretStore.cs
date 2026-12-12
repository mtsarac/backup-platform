namespace BackupPlatform.SecretProviders.Abstractions;

public class SecretUnavailableException : InvalidOperationException
{
    public SecretUnavailableException() : base("The referenced secret is unavailable.") { }
    protected SecretUnavailableException(string message) : base(message) { }
}

public sealed class SecretUndecryptableException : SecretUnavailableException
{
    public SecretUndecryptableException() : base("The referenced secret cannot be decrypted.") { }
}

public interface ISecretStore : ISecretProvider
{
    Task SetAsync(SecretReference reference, SecretValue value, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(SecretReference reference, CancellationToken cancellationToken);

    Task<bool> DestroyAsync(SecretReference reference, CancellationToken cancellationToken);

    Task<bool> ExistsAsync(SecretReference reference, CancellationToken cancellationToken);
}

public interface ISecretCiphertextRepository
{
    Task<string?> GetAsync(string name, CancellationToken cancellationToken);

    Task SetAsync(string name, string ciphertext, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(string name, CancellationToken cancellationToken);

    Task<bool> DestroyAsync(string name, CancellationToken cancellationToken);

    Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken cancellationToken);
}
