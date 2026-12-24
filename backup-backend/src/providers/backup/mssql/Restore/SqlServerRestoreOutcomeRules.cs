using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL.Discovery;

namespace BackupPlatform.BackupProviders.MSSQL.Restore;

public static class SqlServerRestoreWarningCodes
{
    public const string SessionsDisconnected = "target-sessions-disconnected";

    public const string DatabaseLeftRestoring = "database-left-restoring";

    public const string DatabaseMissingAfterRestore = "database-missing-after-restore";

    public const string DatabaseLeftSingleUser = "database-left-single-user";

    public const string UserAccessChanged = "user-access-changed";

    public const string RestoredToEndOfLog = "restored-to-end-of-log";
    public const string ClockChangedNearChosenTime = "clock-changed-near-chosen-time";

    public const string UserAccessNormalized = "user-access-normalized";

    public const string TargetStateUnreadable = "target-state-unreadable";

    public const string TargetStateUnexpected = "target-state-unexpected";

    public const string BackupWithoutChecksums = "backup-without-checksums";

    public const string ExistingFilesReused = "existing-files-reused";
}

internal sealed record SqlServerRestoreOutcomeInput(
    DatabaseRestoreMode Mode,
    bool RestoreIssued,
    bool RestoreSucceeded,
    bool AccessChanged,
    SqlServerObservedDatabase? Before,
    bool Observable,
    SqlServerObservedDatabase? After);

internal sealed record SqlServerRestoreOutcome(DatabaseRestoreTargetState TargetState, string? DatabaseState, IReadOnlyList<BackupWarning> Warnings);

internal static class SqlServerRestoreOutcomeRules
{
    public static string? StateText(SqlServerDatabaseState state) => state switch
    {
        SqlServerDatabaseState.Online => "ONLINE",
        SqlServerDatabaseState.Restoring => "RESTORING",
        SqlServerDatabaseState.Recovering => "RECOVERING",
        SqlServerDatabaseState.RecoveryPending => "RECOVERY_PENDING",
        SqlServerDatabaseState.Suspect => "SUSPECT",
        SqlServerDatabaseState.Emergency => "EMERGENCY",
        SqlServerDatabaseState.Offline => "OFFLINE",
        _ => null
    };

    public static SqlServerRestoreOutcome Determine(SqlServerRestoreOutcomeInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var warnings = new List<BackupWarning>();
        var after = input.Observable ? input.After : null;
        var touched = input.RestoreIssued || input.AccessChanged;

        if (!input.Observable)
        {
            if (!touched)
            {
                return new SqlServerRestoreOutcome(DatabaseRestoreTargetState.NotModified, null, warnings);
            }

            warnings.Add(new BackupWarning(SqlServerRestoreWarningCodes.TargetStateUnreadable,
                "The condition of the target database could not be read after the attempt; check it before using it."));
            return new SqlServerRestoreOutcome(DatabaseRestoreTargetState.Unknown, null, warnings);
        }

        var databaseState = after?.StateDescription;

        if (input.RestoreSucceeded)
        {
            if (after is { State: SqlServerDatabaseState.Online, UserAccess: SqlServerUserAccess.MultiUser })
            {
                return new SqlServerRestoreOutcome(DatabaseRestoreTargetState.Online, databaseState, warnings);
            }

            warnings.Add(new BackupWarning(SqlServerRestoreWarningCodes.TargetStateUnexpected,
                "The restore finished but the database is not ONLINE and MULTI_USER; check it before using it."));
            return new SqlServerRestoreOutcome(DatabaseRestoreTargetState.PartiallyRestored, databaseState, warnings);
        }

        if (!touched)
        {
            return new SqlServerRestoreOutcome(DatabaseRestoreTargetState.NotModified, databaseState, warnings);
        }

        if (!input.RestoreIssued)
        {
            if (after is { UserAccess: not SqlServerUserAccess.MultiUser } && input.Mode == DatabaseRestoreMode.ReplaceExistingDatabase)
            {
                warnings.Add(new BackupWarning(SqlServerRestoreWarningCodes.DatabaseLeftSingleUser,
                    "The database was switched to SINGLE_USER mode for the restore and could not be switched back; run ALTER DATABASE ... SET MULTI_USER."));
                return new SqlServerRestoreOutcome(DatabaseRestoreTargetState.PartiallyRestored, databaseState, warnings);
            }

            return new SqlServerRestoreOutcome(DatabaseRestoreTargetState.NotModified, databaseState, warnings);
        }

        if (input.Mode != DatabaseRestoreMode.ReplaceExistingDatabase)
        {
            if (after is null)
            {
                return new SqlServerRestoreOutcome(DatabaseRestoreTargetState.NotModified, null, warnings);
            }

            AddStateWarning(warnings, after);
            return new SqlServerRestoreOutcome(DatabaseRestoreTargetState.PartiallyRestored, databaseState, warnings);
        }

        if (after is null)
        {
            warnings.Add(new BackupWarning(SqlServerRestoreWarningCodes.DatabaseMissingAfterRestore,
                "The database that was to be replaced no longer exists: the restore did not complete and its previous contents are gone."));
            return new SqlServerRestoreOutcome(DatabaseRestoreTargetState.PartiallyRestored, null, warnings);
        }

        var sameDatabase = input.Before is { } before
            && before.DatabaseId == after.DatabaseId
            && before.CreateDate == after.CreateDate
            && after.State == SqlServerDatabaseState.Online;
        if (sameDatabase && after.UserAccess == SqlServerUserAccess.MultiUser)
        {
            return new SqlServerRestoreOutcome(DatabaseRestoreTargetState.NotModified, databaseState, warnings);
        }

        if (sameDatabase)
        {
            warnings.Add(new BackupWarning(SqlServerRestoreWarningCodes.DatabaseLeftSingleUser,
                "The database was switched to SINGLE_USER mode for the restore and could not be switched back; run ALTER DATABASE ... SET MULTI_USER."));
            return new SqlServerRestoreOutcome(DatabaseRestoreTargetState.PartiallyRestored, databaseState, warnings);
        }

        AddStateWarning(warnings, after);
        return new SqlServerRestoreOutcome(DatabaseRestoreTargetState.PartiallyRestored, databaseState, warnings);
    }

    private static void AddStateWarning(List<BackupWarning> warnings, SqlServerObservedDatabase after)
    {
        if (after.State == SqlServerDatabaseState.Restoring)
        {
            warnings.Add(new BackupWarning(SqlServerRestoreWarningCodes.DatabaseLeftRestoring,
                "The database was left in RESTORING state and is not usable. Restore again over it (replace) or drop it."));
        }
    }
}
