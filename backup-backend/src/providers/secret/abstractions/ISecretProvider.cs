namespace BackupPlatform.SecretProviders.Abstractions;

public sealed record SecretReference
{
    public SecretReference(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Length > 128 || name.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '_' and not '-' and not '.'))
        {
            throw new ArgumentException("The secret reference is invalid.", nameof(name));
        }
        Name = name;
    }

    public string Name { get; }
}

public sealed class SecretValue(string value)
{
    private readonly string _value = value ?? throw new ArgumentNullException(nameof(value));
    public string Reveal() => _value;
    public override string ToString() => "[redacted]";
}

public interface ISecretProvider
{
    ValueTask<SecretValue> ResolveAsync(SecretReference reference, CancellationToken cancellationToken);
}
