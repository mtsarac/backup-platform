namespace BackupPlatform.BackupProviders.Abstractions.Database;

public sealed class DatabaseSecret
{
    private readonly string _value;

    public DatabaseSecret(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    public string Reveal() => _value;

    public override string ToString() => "[redacted]";
}

public abstract class DatabaseCredential
{
    private protected DatabaseCredential()
    {
    }
}

public sealed class IntegratedDatabaseCredential : DatabaseCredential
{
    public static IntegratedDatabaseCredential Instance { get; } = new();

    private IntegratedDatabaseCredential()
    {
    }

    public override string ToString() => "Integrated";
}

public sealed class PasswordDatabaseCredential : DatabaseCredential
{
    public PasswordDatabaseCredential(string userName, DatabaseSecret password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentNullException.ThrowIfNull(password);
        UserName = userName;
        Password = password;
    }

    public string UserName { get; }
    public DatabaseSecret Password { get; }

    public override string ToString() => $"Password({UserName})";
}
