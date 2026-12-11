using System.Text.RegularExpressions;

namespace BackupPlatform.BackupProviders.Abstractions.Database;

public static partial class RestoreDatabaseNames
{
    public const string VerificationPrefix = "bp_verify_";

    public const string RollbackPrefix = "bp_old_";

    public static string NewVerificationName() => VerificationPrefix + Guid.NewGuid().ToString("N");

    public static bool IsVerificationName(string? name) => name is not null && VerificationPattern().IsMatch(name);

    public static bool IsRollbackName(string? name) => name is not null && RollbackPattern().IsMatch(name);

    public static bool IsReserved(string? name) => name is not null &&
        (name.StartsWith(VerificationPrefix, StringComparison.OrdinalIgnoreCase) || name.StartsWith(RollbackPrefix, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex("^bp_verify_[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex VerificationPattern();

    [GeneratedRegex("^bp_old_[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex RollbackPattern();
}

public sealed record RestoreVerificationCheck(string CheckId, bool Passed, string ReasonCode, string Message)
{
    public const string DatabaseOnline = "database-online";
    public const string Integrity = "integrity";
    public const string DataReadable = "data-readable";
}

public sealed record RestoreVerificationReport(IReadOnlyList<RestoreVerificationCheck> Checks, int? UserTableCount = null, int? ReadableTableCount = null)
{
    public bool Passed => Checks.Count > 0 && Checks.All(check => check.Passed);
}

public sealed record RestoreVerificationRequest
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromHours(2);

    public RestoreVerificationRequest(string databaseName, TimeSpan? timeout = null)
    {
        if (!RestoreDatabaseNames.IsVerificationName(databaseName))
        {
            throw new ArgumentException("Only a platform verification database can be verified.", nameof(databaseName));
        }

        var value = timeout ?? DefaultTimeout;
        if (value < TimeSpan.FromSeconds(1) || value > TimeSpan.FromDays(7))
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), value, "Timeouts must be between 1 second and 7 days.");
        }

        DatabaseName = databaseName;
        Timeout = value;
    }

    public string DatabaseName { get; }
    public TimeSpan Timeout { get; }
}

public enum DatabaseDropKind
{
    VerificationDatabase = 1,
    RollbackCopy = 2
}

public enum DatabaseDropOutcome
{
    Dropped = 1,
    NotFound,
    Failed
}

public sealed record DatabaseDropRequest
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);

    public DatabaseDropRequest(string databaseName, DatabaseDropKind kind, TimeSpan? timeout = null)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown database kind.");
        }

        var owned = kind == DatabaseDropKind.VerificationDatabase
            ? RestoreDatabaseNames.IsVerificationName(databaseName)
            : RestoreDatabaseNames.IsRollbackName(databaseName);
        if (!owned)
        {
            throw new ArgumentException("Only a database the platform created can be dropped.", nameof(databaseName));
        }

        var value = timeout ?? DefaultTimeout;
        if (value < TimeSpan.FromSeconds(1) || value > TimeSpan.FromHours(12))
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), value, "Timeouts must be between 1 second and 12 hours.");
        }

        DatabaseName = databaseName;
        Kind = kind;
        Timeout = value;
    }

    public string DatabaseName { get; }
    public DatabaseDropKind Kind { get; }
    public TimeSpan Timeout { get; }
}

public sealed record DatabaseDropResult(DatabaseDropOutcome Outcome, string? ReasonCode = null)
{
    public bool Removed => Outcome is DatabaseDropOutcome.Dropped or DatabaseDropOutcome.NotFound;
}

public interface IRestoreVerificationProvider
{
    Task<RestoreVerificationReport> VerifyDatabaseAsync(
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        RestoreVerificationRequest request,
        CancellationToken cancellationToken);

    Task<DatabaseDropResult> DropDatabaseAsync(
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        DatabaseDropRequest request,
        CancellationToken cancellationToken);
}
