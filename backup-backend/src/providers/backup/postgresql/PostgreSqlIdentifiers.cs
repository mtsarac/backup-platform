using System.Text;

namespace BackupPlatform.BackupProviders.PostgreSql;

internal static class PostgreSqlIdentifiers
{
    public const int MaxBytes = 63;

    public static bool IsValidDatabaseName(string? name) =>
        !string.IsNullOrEmpty(name) && name == name.Trim() && !name.Any(char.IsControl) && Encoding.UTF8.GetByteCount(name) <= MaxBytes;

    public static string Quote(string name)
    {
        if (name.Contains('\0'))
        {
            throw new ArgumentException("An identifier cannot contain NUL.", nameof(name));
        }

        return "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    public static bool IsProtectedDatabase(string name) =>
        name.Equals("postgres", StringComparison.OrdinalIgnoreCase) || name.Equals("template0", StringComparison.OrdinalIgnoreCase)
        || name.Equals("template1", StringComparison.OrdinalIgnoreCase);

    public static string ScratchDatabaseName() => $"bp_restore_{Guid.NewGuid():N}"[..27];
}
