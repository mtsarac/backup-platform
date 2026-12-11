using System.Text.RegularExpressions;

namespace BackupPlatform.Domain.Restores;

public static partial class PlatformDatabaseNames
{
    public const string VerificationPrefix = "bp_verify_";
    public const string RollbackPrefix = "bp_old_";

    public static string NewVerificationName() => VerificationPrefix + Guid.NewGuid().ToString("N");

    public static bool IsVerification(string? name) => name is not null && VerificationPattern().IsMatch(name);

    public static bool IsRollback(string? name) => name is not null && RollbackPattern().IsMatch(name);

    public static bool IsReserved(string? name) => name is not null &&
        (name.StartsWith(VerificationPrefix, StringComparison.OrdinalIgnoreCase) || name.StartsWith(RollbackPrefix, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex("^bp_verify_[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex VerificationPattern();

    [GeneratedRegex("^bp_old_[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex RollbackPattern();
}

public enum RestoreCleanupKind
{
    None = 1,
    VerificationDatabase = 2,
    RollbackCopy = 3
}

public enum RestoreCleanupState
{
    Idle = 1,
    Retained = 2,
    Pending = 3,
    Completed = 4
}

public sealed record RestoreCleanup
{
    public const int MaxAutomaticAttempts = 8;
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(1);

    public static RestoreCleanup None { get; } = new();

    public RestoreCleanupKind Kind { get; init; } = RestoreCleanupKind.None;
    public string? DatabaseName { get; init; }
    public RestoreCleanupState State { get; init; } = RestoreCleanupState.Idle;
    public int Attempts { get; init; }
    public DateTimeOffset? NextAttemptAt { get; init; }
    public Guid? LeaseToken { get; init; }
    public DateTimeOffset? LeaseExpiresAt { get; init; }
    public string? LastFailureCode { get; init; }
    public DateTimeOffset? UpdatedAt { get; init; }
    public Guid? RequestedByUserId { get; init; }

    public bool IsPending => State == RestoreCleanupState.Pending;

    public bool NeedsAttention(DateTimeOffset now) => IsPending && (LeaseToken is null ? NextAttemptAt is null : LeaseExpiresAt <= now && Attempts >= MaxAutomaticAttempts);

    internal static RestoreCleanup ForVerification(string databaseName)
    {
        if (!PlatformDatabaseNames.IsVerification(databaseName)) throw new ArgumentException("A verification owns only a platform verification database.");
        return new RestoreCleanup { Kind = RestoreCleanupKind.VerificationDatabase, DatabaseName = databaseName };
    }

    internal static RestoreCleanup Retain(string databaseName, DateTimeOffset now)
    {
        if (!PlatformDatabaseNames.IsRollback(databaseName)) throw new ArgumentException("Only a platform rollback database can be retained.");
        return new RestoreCleanup { Kind = RestoreCleanupKind.RollbackCopy, DatabaseName = databaseName, State = RestoreCleanupState.Retained, UpdatedAt = now };
    }

    internal RestoreCleanup Ended(bool removed, DateTimeOffset now) => Kind != RestoreCleanupKind.VerificationDatabase || State != RestoreCleanupState.Idle
        ? this
        : removed
            ? this with { State = RestoreCleanupState.Completed, UpdatedAt = now }
            : this with { State = RestoreCleanupState.Pending, NextAttemptAt = now, UpdatedAt = now };

    internal bool TryRequest(DateTimeOffset now, Guid? userId, out RestoreCleanup next)
    {
        next = this;
        if (!CanBeRequested(now)) return false;
        next = this with
        {
            State = RestoreCleanupState.Pending, Attempts = 0, NextAttemptAt = now, LeaseToken = null, LeaseExpiresAt = null, UpdatedAt = now, RequestedByUserId = userId
        };
        return true;
    }

    public bool CanBeRequested(DateTimeOffset now) => State is RestoreCleanupState.Retained or RestoreCleanupState.Pending && !(LeaseToken is not null && LeaseExpiresAt > now);

    public bool CanLease(DateTimeOffset now) => IsPending && (LeaseToken is null ? NextAttemptAt <= now : LeaseExpiresAt <= now && Attempts < MaxAutomaticAttempts);

    internal RestoreCleanup Leased(Guid token, DateTimeOffset now, TimeSpan duration)
    {
        if (!CanLease(now)) throw new InvalidOperationException("The cleanup cannot be leased.");
        if (token == Guid.Empty || duration <= TimeSpan.Zero) throw new ArgumentException("Invalid cleanup lease.");
        return this with { Attempts = Attempts + 1, LeaseToken = token, LeaseExpiresAt = now + duration, NextAttemptAt = null, UpdatedAt = now };
    }

    internal RestoreCleanup Reported(Guid token, bool removed, string? failureCode, DateTimeOffset now)
    {
        if (State == RestoreCleanupState.Completed) return this;
        if (!IsPending || token == Guid.Empty || LeaseToken != token) throw new InvalidOperationException("The cleanup lease is not current.");
        if (removed) return this with { State = RestoreCleanupState.Completed, LeaseToken = null, LeaseExpiresAt = null, NextAttemptAt = null, LastFailureCode = null, UpdatedAt = now };
        var next = Attempts >= MaxAutomaticAttempts ? (DateTimeOffset?)null : now + Backoff(Attempts);
        return this with { LeaseToken = null, LeaseExpiresAt = null, NextAttemptAt = next, LastFailureCode = failureCode, UpdatedAt = now };
    }

    public static TimeSpan Backoff(int attempts) => TimeSpan.FromMinutes(Math.Min(MaxBackoff.TotalMinutes, Math.Pow(2, Math.Clamp(attempts - 1, 0, 10))));
}
