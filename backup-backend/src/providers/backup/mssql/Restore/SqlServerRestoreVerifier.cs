using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL.Backup;
using BackupPlatform.BackupProviders.MSSQL.Connectivity;
using BackupPlatform.BackupProviders.MSSQL.Discovery;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.BackupProviders.MSSQL.Restore;

internal static class SqlServerVerificationReasons
{
    public const string Ok = "ok";
    public const string DatabaseNotOnline = "database-not-online";
    public const string IntegrityCheckFailed = "integrity-check-failed";
    public const string IntegrityCheckTimeout = "integrity-check-timeout";
    public const string TableUnreadable = "table-unreadable";
    public const string Timeout = "timeout";
    public const string PermissionDenied = "permission-denied";
    public const string AuthenticationFailed = "authentication-failed";
    public const string ConnectionFailed = "connection-failed";
    public const string UnexpectedError = "unexpected-error";
    public const string UnsupportedKind = "unsupported-kind";
    public const string DatabaseInUse = "database-in-use";
    public const string DropFailed = "drop-failed";

    public static string ForKind(DatabaseFailureKind kind) => kind switch
    {
        DatabaseFailureKind.Timeout => Timeout,
        DatabaseFailureKind.PermissionDenied => PermissionDenied,
        DatabaseFailureKind.AuthenticationFailed => AuthenticationFailed,
        DatabaseFailureKind.Unreachable => ConnectionFailed,
        DatabaseFailureKind.ServerCertificateUntrusted => RestoreReasonCodes.ServerCertificateUntrusted,
        _ => UnexpectedError
    };
}

internal sealed partial class SqlServerRestoreVerifier(ILogger logger, TimeProvider time, SqlServerRestoreSettings settings)
{
    internal const int MaxTablesRead = 500;

    private const int DatabaseDoesNotExist = 3701;
    private const int DatabaseInUse = 3702;
    private const int DeadlockVictim = 1205;
    private const int MaxDropAttempts = 3;

    public async Task<RestoreVerificationReport> VerifyAsync(
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        RestoreVerificationRequest request,
        CancellationToken cancellationToken)
    {
        var started = time.GetTimestamp();
        TimeSpan Remaining() => request.Timeout - time.GetElapsedTime(started);

        SqlServerSession session;
        try
        {
            session = await SqlServerSession.OpenAsync(connection, credential, logger, cancellationToken).ConfigureAwait(false);
        }
        catch (DatabaseProviderException exception)
        {
            return Failed(RestoreVerificationCheck.DatabaseOnline, exception.Kind);
        }

        await using (session.ConfigureAwait(false))
        {
            var checks = new List<RestoreVerificationCheck>(3);

            SqlServerObservedDatabase? observed;
            try
            {
                observed = await SqlServerRestoreTargetReader.ObserveAsync(session, request.DatabaseName, cancellationToken).ConfigureAwait(false);
            }
            catch (DatabaseProviderException exception)
            {
                return Failed(RestoreVerificationCheck.DatabaseOnline, exception.Kind);
            }

            if (observed is not { State: SqlServerDatabaseState.Online })
            {
                checks.Add(new RestoreVerificationCheck(RestoreVerificationCheck.DatabaseOnline, false, SqlServerVerificationReasons.DatabaseNotOnline,
                    "The verification database does not exist or is not online."));
                return new RestoreVerificationReport(checks);
            }

            checks.Add(new RestoreVerificationCheck(RestoreVerificationCheck.DatabaseOnline, true, SqlServerVerificationReasons.Ok, "The verification database is online."));

            var integrity = await CheckIntegrityAsync(session, request.DatabaseName, Remaining(), cancellationToken).ConfigureAwait(false);
            checks.Add(integrity);
            if (!integrity.Passed)
            {
                return new RestoreVerificationReport(checks);
            }

            var (readable, total, read) = await ReadTablesAsync(session, request.DatabaseName, Remaining, cancellationToken).ConfigureAwait(false);
            checks.Add(readable);
            return new RestoreVerificationReport(checks, total, read);
        }
    }

    public async Task<DatabaseDropResult> DropAsync(
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        DatabaseDropRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Kind != DatabaseDropKind.VerificationDatabase || !RestoreDatabaseNames.IsVerificationName(request.DatabaseName))
        {
            return new DatabaseDropResult(DatabaseDropOutcome.Failed, SqlServerVerificationReasons.UnsupportedKind);
        }

        var started = time.GetTimestamp();
        TimeSpan Remaining(TimeSpan cap) => Max1s(Min(request.Timeout - time.GetElapsedTime(started), cap));

        SqlServerSession session;
        try
        {
            session = await SqlServerSession.OpenAsync(connection, credential, logger, cancellationToken).ConfigureAwait(false);
        }
        catch (DatabaseProviderException exception)
        {
            return new DatabaseDropResult(DatabaseDropOutcome.Failed, SqlServerVerificationReasons.ForKind(exception.Kind));
        }

        await using (session.ConfigureAwait(false))
        {
            try
            {
                var observed = await SqlServerRestoreTargetReader.ObserveAsync(session, request.DatabaseName, cancellationToken).ConfigureAwait(false);
                if (observed is null)
                {
                    return new DatabaseDropResult(DatabaseDropOutcome.NotFound);
                }

                if (observed.State == SqlServerDatabaseState.Online)
                {
                    await TryAsync(session, SqlServerRestoreCommandBuilder.BuildSetSingleUser(request.DatabaseName), Remaining(settings.AccessChangeTimeout), cancellationToken).ConfigureAwait(false);
                }

                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        await session.ExecuteAsync(
                            $"DROP DATABASE {SqlServerBackupCommandBuilder.QuoteIdentifier(request.DatabaseName)};",
                            Remaining(request.Timeout), onInfoMessage: null, cancellationToken).ConfigureAwait(false);
                        return new DatabaseDropResult(DatabaseDropOutcome.Dropped);
                    }
                    catch (SqlException exception) when (exception.Number == DeadlockVictim && attempt < MaxDropAttempts && !cancellationToken.IsCancellationRequested)
                    {
                        LogDropFailed(logger, exception, exception.Number);
                        await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            catch (DatabaseProviderException exception)
            {
                return new DatabaseDropResult(DatabaseDropOutcome.Failed, SqlServerVerificationReasons.ForKind(exception.Kind));
            }
            catch (SqlException exception) when (!cancellationToken.IsCancellationRequested)
            {
                LogDropFailed(logger, exception, exception.Number);
                return exception.Number switch
                {
                    DatabaseDoesNotExist => new DatabaseDropResult(DatabaseDropOutcome.NotFound),
                    DatabaseInUse => new DatabaseDropResult(DatabaseDropOutcome.Failed, SqlServerVerificationReasons.DatabaseInUse),
                    _ => new DatabaseDropResult(DatabaseDropOutcome.Failed, DropReason(exception.Number))
                };
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
        }
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private static TimeSpan Max1s(TimeSpan value) => value < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : value;

    private static string DropReason(int number) => SqlServerFailureClassifier.ClassifyNumber(number, SqlServerOperationPhase.Command).Kind switch
    {
        DatabaseFailureKind.Unexpected => SqlServerVerificationReasons.DropFailed,
        var kind => SqlServerVerificationReasons.ForKind(kind)
    };

    private async Task TryAsync(SqlServerSession session, string sql, TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            await session.ExecuteAsync(sql, timeout, onInfoMessage: null, cancellationToken).ConfigureAwait(false);
        }
        catch (SqlException exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogDropFailed(logger, exception, exception.Number);
        }
    }

    private async Task<RestoreVerificationCheck> CheckIntegrityAsync(SqlServerSession session, string database, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var sql = $"DBCC CHECKDB({SqlServerBackupCommandBuilder.QuoteStringLiteral(database)}) WITH NO_INFOMSGS, ALL_ERRORMSGS;";
        if (timeout < TimeSpan.FromSeconds(1))
        {
            return new RestoreVerificationCheck(RestoreVerificationCheck.Integrity, false, SqlServerVerificationReasons.IntegrityCheckTimeout, "The integrity check ran out of time.");
        }

        try
        {
            await session.ExecuteAsync(sql, timeout, onInfoMessage: null, cancellationToken).ConfigureAwait(false);
            return new RestoreVerificationCheck(RestoreVerificationCheck.Integrity, true, SqlServerVerificationReasons.Ok, "DBCC CHECKDB reported no errors.");
        }
        catch (SqlException exception) when (!cancellationToken.IsCancellationRequested)
        {
            var numbers = exception.Errors.Cast<SqlError>().Select(static error => error.Number).ToArray();
            LogCheckFailed(logger, RestoreVerificationCheck.Integrity, exception.Number, exception.Class, exception.State, exception.GetType().Name, string.Join(",", numbers.Distinct()));
            return IntegrityCheckFrom(numbers);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
    }

    internal static RestoreVerificationCheck IntegrityCheckFrom(IReadOnlyList<int> numbers)
    {
        if (numbers.Any(IsConsistencyError))
        {
            return new RestoreVerificationCheck(RestoreVerificationCheck.Integrity, false, SqlServerVerificationReasons.IntegrityCheckFailed, "DBCC CHECKDB reported errors.");
        }

        foreach (var kind in new[] { DatabaseFailureKind.Timeout, DatabaseFailureKind.PermissionDenied, DatabaseFailureKind.AuthenticationFailed, DatabaseFailureKind.Unreachable })
        {
            foreach (var number in numbers)
            {
                if (SqlServerFailureClassifier.ClassifyNumber(number, SqlServerOperationPhase.Command).Kind == kind)
                {
                    return IntegrityCheckFromNumber(number);
                }
            }
        }

        return IntegrityCheckFromNumber(numbers[0]);
    }

    private static RestoreVerificationCheck IntegrityCheckFromNumber(int number)
    {
        var kind = SqlServerFailureClassifier.ClassifyNumber(number, SqlServerOperationPhase.Command).Kind;
        return kind switch
        {
            DatabaseFailureKind.Timeout => new RestoreVerificationCheck(RestoreVerificationCheck.Integrity, false, SqlServerVerificationReasons.IntegrityCheckTimeout, "The integrity check ran out of time."),
            DatabaseFailureKind.PermissionDenied => new RestoreVerificationCheck(RestoreVerificationCheck.Integrity, false, SqlServerVerificationReasons.PermissionDenied, "The login may not run DBCC CHECKDB on the verification database."),
            _ when IsConsistencyError(number) => new RestoreVerificationCheck(RestoreVerificationCheck.Integrity, false, SqlServerVerificationReasons.IntegrityCheckFailed, "DBCC CHECKDB reported errors."),
            _ => new RestoreVerificationCheck(RestoreVerificationCheck.Integrity, false, SqlServerVerificationReasons.ForKind(kind), $"DBCC CHECKDB could not complete (SQL error {number}).")
        };
    }

    private static bool IsConsistencyError(int number) => number switch
    {
        823 or 824 or 825 or 605 or 608 or 2511 or 2512 or 2515 or 2531 or 2575 or 7965 => true,
        >= 8900 and <= 8999 and not (8902 or 8907 or 8908 or 8911 or 8912 or 8915 or 8916 or 8917 or 8918 or 8920 or 8921 or 8922 or 8923 or 8924 or 8949 or 8950 or 8953 or 8954 or 8955 or 8956 or 8957 or 8958 or 8966 or 8967 or 8975 or 8983 or 8986 or 8987 or 8988 or 8989 or 8990 or 8991 or 8992 or 8997 or 8999) => true,
        _ => false
    };

    private async Task<(RestoreVerificationCheck Check, int? Total, int? Read)> ReadTablesAsync(
        SqlServerSession session, string database, Func<TimeSpan> remaining, CancellationToken cancellationToken)
    {
        var quoted = SqlServerBackupCommandBuilder.QuoteIdentifier(database);
        IReadOnlyList<(string Schema, string Table, int Total)> tables;
        try
        {
            tables = await session.QueryAsync(
                "verify-list-tables",
                $"SELECT TOP ({MaxTablesRead}) s.name, t.name, CONVERT(int, COUNT(*) OVER ()) FROM {quoted}.sys.tables AS t " +
                $"JOIN {quoted}.sys.schemas AS s ON s.schema_id = t.schema_id WHERE t.is_ms_shipped = 0 AND t.is_external = 0 ORDER BY s.name, t.name;",
                bind: null,
                reader => (reader.GetString(0), reader.GetString(1), reader.GetInt32(2)),
                cancellationToken).ConfigureAwait(false);
        }
        catch (DatabaseProviderException exception)
        {
            return (new RestoreVerificationCheck(RestoreVerificationCheck.DataReadable, false, SqlServerVerificationReasons.ForKind(exception.Kind),
                "The user tables of the verification database could not be listed."), null, null);
        }

        var total = tables.Count == 0 ? 0 : tables[0].Total;
        var read = 0;
        foreach (var (schema, table, _) in tables)
        {
            var budget = remaining();
            if (budget < TimeSpan.FromSeconds(1))
            {
                return (new RestoreVerificationCheck(RestoreVerificationCheck.DataReadable, false, SqlServerVerificationReasons.Timeout,
                    "Reading the user tables ran out of time."), total, read);
            }

            try
            {
                await session.ExecuteAsync(
                    $"SELECT COUNT_BIG(*) FROM {quoted}.{SqlServerBackupCommandBuilder.QuoteIdentifier(schema)}.{SqlServerBackupCommandBuilder.QuoteIdentifier(table)};",
                    budget, onInfoMessage: null, cancellationToken).ConfigureAwait(false);
                read++;
            }
            catch (SqlException exception) when (!cancellationToken.IsCancellationRequested)
            {
                LogCheckFailed(logger, RestoreVerificationCheck.DataReadable, exception.Number, exception.Class, exception.State, exception.GetType().Name, exception.Number.ToString(System.Globalization.CultureInfo.InvariantCulture));
                var kind = SqlServerFailureClassifier.ClassifyNumber(exception.Number, SqlServerOperationPhase.Command).Kind;
                var reason = kind is DatabaseFailureKind.Timeout or DatabaseFailureKind.PermissionDenied ? SqlServerVerificationReasons.ForKind(kind) : SqlServerVerificationReasons.TableUnreadable;
                return (new RestoreVerificationCheck(RestoreVerificationCheck.DataReadable, false, reason, "A user table of the verification database could not be read."), total, read);
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
        }

        var message = total > read
            ? $"Read {read} of {total} user tables (the first {MaxTablesRead})."
            : $"Read all {total} user tables.";
        return (new RestoreVerificationCheck(RestoreVerificationCheck.DataReadable, true, SqlServerVerificationReasons.Ok, message), total, read);
    }

    private static RestoreVerificationReport Failed(string checkId, DatabaseFailureKind kind) => new([
        new RestoreVerificationCheck(checkId, false, SqlServerVerificationReasons.ForKind(kind), SqlServerFailureClassifier.MessageFor(kind))]);

    [LoggerMessage(EventId = 45, Level = LogLevel.Warning, Message = "SQL Server verification check failed: Check={Check} SqlErrorNumber={SqlErrorNumber} SqlErrorClass={SqlErrorClass} SqlErrorState={SqlErrorState} SqlErrorNumbers={SqlErrorNumbers} ExceptionType={ExceptionType}")]
    private static partial void LogCheckFailed(ILogger logger, string check, int sqlErrorNumber, int sqlErrorClass, int sqlErrorState, string exceptionType, string sqlErrorNumbers);

    [LoggerMessage(EventId = 46, Level = LogLevel.Warning, Message = "SQL Server verification database drop step failed: SqlErrorNumber={SqlErrorNumber}")]
    private static partial void LogDropFailed(ILogger logger, Exception exception, int sqlErrorNumber);
}
