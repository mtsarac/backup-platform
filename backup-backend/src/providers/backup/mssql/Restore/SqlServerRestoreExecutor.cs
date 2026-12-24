using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL.Connectivity;
using BackupPlatform.BackupProviders.MSSQL.Discovery;
using BackupPlatform.BackupProviders.MSSQL.PreChecks;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.BackupProviders.MSSQL.Restore;

internal sealed record SqlServerRestoreSettings(TimeSpan AccessChangeTimeout)
{
    public static SqlServerRestoreSettings Default { get; } = new(TimeSpan.FromMinutes(5));
}

internal sealed partial class SqlServerRestoreExecutor(ILogger logger, TimeProvider time, SqlServerRestoreSettings settings)
{
    public async Task<DatabaseRestoreResult> ExecuteAsync(
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        DatabaseRestoreRequest request,
        IProgress<RestoreProgress>? progress,
        CancellationToken cancellationToken)
    {
        var sequence = Prepare(request);
        var startedAt = time.GetUtcNow();
        var reporter = new SqlServerRestoreProgressReporter(progress, time, logger);
        var run = new RestoreRun();
        if (sequence.PreCheckFailure is { } refused)
        {
            run.Fail(refused, RestoreExecutionStage.PreparingTarget);
        }

        SqlServerSession? session = null;
        try
        {
            if (run.Failure is null)
            {
                try
                {
                    session = await SqlServerSession.OpenAsync(connection, credential, logger, cancellationToken).ConfigureAwait(false);
                }
                catch (DatabaseProviderException exception)
                {
                    run.ConnectFailed = true;
                    run.Fail(SqlServerRestoreFailureClassifier.FromConnection(exception), reporter.CurrentStage);
                }
            }

            if (session is not null && run.Failure is null)
            {
                await StepsAsync(session, sequence, request, reporter, run, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            run.Cancelled = true;
        }
        catch (DatabaseProviderException exception)
        {
            run.Fail(SqlServerRestoreFailureClassifier.FromConnection(exception), reporter.CurrentStage);
        }
        catch (Exception exception)
        {
            LogUnexpectedFailure(logger, exception, reporter.CurrentStage);
            run.Fail(
                new SqlServerRestoreFailureInfo(RestoreFailureKind.SqlRestoreFailed, SqlServerRestoreReasons.UnexpectedError,
                    "An unexpected error stopped the restore. Details are in the agent log.", BackupFailureCause.Unclassified),
                reporter.CurrentStage);
        }
        finally
        {
            if (run.AccessChanged && !run.RestoreSucceeded)
            {
                await RestoreMultiUserAsync(session, connection, credential, request, sequence, run).ConfigureAwait(false);
            }

            if (session is not null)
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }
        }

        var after = await ObserveAfterAsync(connection, credential, request, run).ConfigureAwait(false);
        var outcome = SqlServerRestoreOutcomeRules.Determine(new SqlServerRestoreOutcomeInput(
            request.Mode, run.RestoreIssued, run.RestoreSucceeded, run.AccessChanged, run.Before, after.Observable, after.Database));

        var warnings = new List<BackupWarning>(run.Warnings);
        warnings.AddRange(outcome.Warnings);

        DatabaseRestoreStatus status;
        RestoreFailure? failure;
        if (outcome.TargetState == DatabaseRestoreTargetState.Online)
        {
            status = DatabaseRestoreStatus.Succeeded;
            failure = null;
        }
        else if (run.Cancelled)
        {
            status = DatabaseRestoreStatus.Cancelled;
            failure = new RestoreFailure(RestoreFailureKind.Cancelled, reporter.CurrentStage, SqlServerRestoreReasons.RestoreCancelled, "The restore was cancelled.");
        }
        else
        {
            status = DatabaseRestoreStatus.Failed;
            failure = run.Failure
                ?? new RestoreFailure(RestoreFailureKind.SqlRestoreFailed, RestoreExecutionStage.Finalizing, SqlServerRestoreReasons.TargetNotOnline,
                    "The restore finished but the database is not ONLINE and MULTI_USER, so it was not reported as restored.");
        }

        return new DatabaseRestoreResult(
            status, failure, outcome.TargetState, outcome.DatabaseState, startedAt, time.GetUtcNow(),
            run.RestoreStartedAt, run.RestoreFinishedAt, request.Plan.Mappings, warnings, stepOutcomes: run.StepOutcomes);
    }

    internal static RestoreSequence Prepare(DatabaseRestoreRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var steps = request.Steps;
        var anchor = steps[0].Inspection;

        var mappings = request.Plan.Mappings;
        if (mappings.Any(mapping => mapping.Kind is not (RestoreFileKind.Data or RestoreFileKind.Log))
            || anchor.Files.Count != mappings.Count
            || !anchor.Files.All(file => mappings.Count(mapping =>
                string.Equals(mapping.LogicalName, file.LogicalName, StringComparison.OrdinalIgnoreCase) && mapping.Kind == file.Kind) == 1))
        {
            throw new ArgumentException("The plan must map every data and log file of the backup exactly once and no other file.", nameof(request));
        }

        var kinds = steps.Select(step => step.Inspection.Header.Kind).ToArray();
        var firstLog = Array.IndexOf(kinds, RestoreBackupKind.TransactionLog);
        var firstDifferential = Array.IndexOf(kinds, RestoreBackupKind.Differential);
        if (kinds[0] != RestoreBackupKind.Database
            || kinds.Skip(1).Any(kind => kind is not (RestoreBackupKind.Differential or RestoreBackupKind.TransactionLog))
            || (firstLog >= 0 && kinds.Skip(firstLog).Any(kind => kind != RestoreBackupKind.TransactionLog))
            || (firstDifferential >= 0 && firstLog >= 0 && firstDifferential > firstLog)
            || kinds.Count(kind => kind == RestoreBackupKind.Differential) > 1)
        {
            throw new ArgumentException("A restore sequence is a full backup, an optional differential, then transaction logs.", nameof(request));
        }

        if (FindBulkLoggedInterior(request) is { } interior)
        {
            return new RestoreSequence([], string.Empty, string.Empty,
                new SqlServerRestoreFailureInfo(RestoreFailureKind.PreCheckFailed, SqlServerRestoreReasons.BulkLoggedInteriorUnsupported,
                    $"The restore time falls inside a transaction log that contains bulk-logged changes (part {interior}). Choose the end of that log or an earlier time.",
                    BackupFailureCause.Unclassified));
        }

        var replace = request.Mode == DatabaseRestoreMode.ReplaceExistingDatabase;
        var statements = new List<RestoreStepStatement>();
        for (var index = 0; index < steps.Count; index++)
        {
            var step = steps[index];
            var final = index == steps.Count - 1;
            var checksum = step.Inspection.Header.HasChecksums;
            var sql = step.Inspection.Header.Kind switch
            {
                RestoreBackupKind.Database when index == 0 => SqlServerRestoreCommandBuilder.BuildRestoreDatabase(
                    request.DatabaseName, step.ServerFile, mappings, replace, checksum, stats: true, withRecovery: final),
                RestoreBackupKind.Differential => SqlServerRestoreCommandBuilder.BuildRestoreDifferential(
                    request.DatabaseName, step.ServerFile, checksum, stats: true, withRecovery: final),
                RestoreBackupKind.TransactionLog => SqlServerRestoreCommandBuilder.BuildRestoreLog(
                    request.DatabaseName, step.ServerFile, checksum, stats: true, withRecovery: final,
                    stopAt: final ? request.StopAt : null),
                _ => throw new ArgumentException("Only full, differential and transaction log backups can be restored.", nameof(request))
            };
            statements.Add(new RestoreStepStatement(index + 1, step.Inspection.Header.Kind, sql));
        }

        return new RestoreSequence(statements,
            SqlServerRestoreCommandBuilder.BuildSetSingleUser(request.DatabaseName),
            SqlServerRestoreCommandBuilder.BuildSetMultiUser(request.DatabaseName), null);
    }

    private static int? FindBulkLoggedInterior(DatabaseRestoreRequest request)
    {
        var header = request.Steps[^1].Inspection.Header;
        return request.StopAt is { } stopAt && header is { Kind: RestoreBackupKind.TransactionLog, HasBulkLoggedData: true }
            && stopAt.DateTime < header.BackupFinishedAt
            ? request.Steps.Count
            : null;
    }

    private async Task StepsAsync(
        SqlServerSession session,
        RestoreSequence sequence,
        DatabaseRestoreRequest request,
        SqlServerRestoreProgressReporter reporter,
        RestoreRun run,
        CancellationToken cancellationToken)
    {
        reporter.EnterStage(RestoreExecutionStage.PreparingTarget);
        var replace = request.Mode == DatabaseRestoreMode.ReplaceExistingDatabase;

        var info = await SqlServerDiscovery.FindDatabaseAsync(session, request.DatabaseName, cancellationToken).ConfigureAwait(false);
        var observed = await SqlServerRestoreTargetReader.ObserveAsync(session, request.DatabaseName, cancellationToken).ConfigureAwait(false);
        var inAvailabilityGroup = replace && info is not null
            ? await SqlServerRestoreTargetReader.OptionalAsync(
                async () => (bool?)await SqlServerRestoreTargetReader.IsInAvailabilityGroupAsync(session, request.DatabaseName, cancellationToken).ConfigureAwait(false), null).ConfigureAwait(false)
            : null;
        var mirrored = replace && info is not null
            ? await SqlServerRestoreTargetReader.OptionalAsync(
                async () => (bool?)await SqlServerRestoreTargetReader.IsMirroredAsync(session, request.DatabaseName, cancellationToken).ConfigureAwait(false), null).ConfigureAwait(false)
            : null;

        var facts = new SqlServerRestoreTargetFacts(null, null, null, info, null, inAvailabilityGroup, mirrored, null);
        var protection = SqlServerRestoreChecks.CheckProtected(request.DatabaseName, request.Mode, facts);
        var exists = SqlServerRestoreChecks.CheckExists(request.Mode, info);
        foreach (var item in new[] { protection, exists })
        {
            if (item is { Status: BackupPreCheckStatus.Failed })
            {
                run.Fail(new SqlServerRestoreFailureInfo(RestoreFailureKind.PreCheckFailed, item.ReasonCode, item.Message, item.Cause), reporter.CurrentStage);
                return;
            }
        }

        run.Before = replace ? observed : null;

        if (replace && request.TerminateActiveConnections && observed is { State: SqlServerDatabaseState.Online })
        {
            var sessions = await SqlServerRestoreTargetReader.OptionalAsync(
                async () => (int?)await SqlServerRestoreTargetReader.CountSessionsAsync(session, request.DatabaseName, cancellationToken).ConfigureAwait(false), null).ConfigureAwait(false);
            if (sessions is null or > 0)
            {
                run.AccessChanged = true;
                if (!await ExecuteStatementAsync(session, sequence.SetSingleUser, settings.AccessChangeTimeout, null, SqlServerRestoreStatement.AccessChange, reporter, run, cancellationToken).ConfigureAwait(false))
                {
                    return;
                }

                if (sessions > 0)
                {
                    run.Warnings.Add(new BackupWarning(SqlServerRestoreWarningCodes.SessionsDisconnected,
                        $"{sessions} session(s) connected to the database were disconnected and their open transactions rolled back so the restore could take the database."));
                }
            }
        }

        reporter.EnterStage(RestoreExecutionStage.Restoring);
        foreach (var statement in sequence.Steps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            run.RestoreIssued = true;
            run.RestoreStartedAt ??= time.GetUtcNow();
            if (!await ExecuteStatementAsync(session, statement.Sql, request.RestoreTimeout, reporter.OnInfoMessage, SqlServerRestoreStatement.Restore, reporter, run, cancellationToken).ConfigureAwait(false))
            {
                run.MarkStep(statement.Ordinal, statement.Kind, "Failed", run.Failure?.ReasonCode);
                return;
            }

            run.MarkStep(statement.Ordinal, statement.Kind, "Applied", null);
        }

        if (!await RecoverAfterClockChangeAsync(session, request, reporter, run, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        run.RestoreFinishedAt = time.GetUtcNow();
        run.RestoreSucceeded = true;
        reporter.ReportPercent(100);

        reporter.EnterStage(RestoreExecutionStage.Finalizing);
        await NormalizeAccessAsync(session, request, sequence, run).ConfigureAwait(false);
    }

    private async Task<bool> RecoverAfterClockChangeAsync(
        SqlServerSession session,
        DatabaseRestoreRequest request,
        SqlServerRestoreProgressReporter reporter,
        RestoreRun run,
        CancellationToken cancellationToken)
    {
        if (request.StopAt is null || request.EndOfLogAfterClockChange is not { } endOfLog)
        {
            return true;
        }

        var observed = await SqlServerRestoreTargetReader.ObserveAsync(session, request.DatabaseName, cancellationToken).ConfigureAwait(false);
        if (observed is { State: SqlServerDatabaseState.Online })
        {
            run.Warnings.Add(new BackupWarning(SqlServerRestoreWarningCodes.ClockChangedNearChosenTime,
                string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"The clock of the source server changed near the chosen time, so the data can go up to {request.ClockChangeMinutes} minutes past it.")));
        }

        if (observed is not { State: SqlServerDatabaseState.Restoring })
        {
            return true;
        }

        if (!await ExecuteStatementAsync(session, SqlServerRestoreCommandBuilder.BuildRecover(request.DatabaseName), request.RestoreTimeout,
            reporter.OnInfoMessage, SqlServerRestoreStatement.Restore, reporter, run, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        run.Warnings.Add(new BackupWarning(SqlServerRestoreWarningCodes.RestoredToEndOfLog,
            string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"The clock of the source server changed near the chosen time, so the last log was restored to its end: the data goes up to {endOfLog.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC.")));
        return true;
    }

    private async Task<bool> ExecuteStatementAsync(
        SqlServerSession session,
        string sql,
        TimeSpan timeout,
        Action<SqlInfoMessageEventArgs>? onInfoMessage,
        SqlServerRestoreStatement statement,
        SqlServerRestoreProgressReporter reporter,
        RestoreRun run,
        CancellationToken cancellationToken)
    {
        try
        {
            await session.ExecuteAsync(sql, timeout, onInfoMessage, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (SqlException exception) when (!cancellationToken.IsCancellationRequested)
        {
            var numbers = SqlServerRestoreFailureClassifier.ErrorNumbers(exception);
            LogStatementFailed(logger, exception, statement.ToString(), string.Join(',', numbers));
            if (numbers.Contains(SqlServerRestoreCommandBuilder.TargetExistsErrorNumber))
            {
                run.RestoreIssued = false;
            }

            run.Fail(SqlServerRestoreFailureClassifier.Classify(statement, numbers), reporter.CurrentStage);
            return false;
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
    }

    private async Task NormalizeAccessAsync(SqlServerSession session, DatabaseRestoreRequest request, RestoreSequence sequence, RestoreRun run)
    {
        try
        {
            var current = await SqlServerRestoreTargetReader.ObserveAsync(session, request.DatabaseName, CancellationToken.None).ConfigureAwait(false);
            if (current is { State: SqlServerDatabaseState.Online, UserAccess: not SqlServerUserAccess.MultiUser })
            {
                await session.ExecuteAsync(sequence.SetMultiUser, settings.AccessChangeTimeout, onInfoMessage: null, CancellationToken.None).ConfigureAwait(false);
                run.Warnings.Add(new BackupWarning(SqlServerRestoreWarningCodes.UserAccessNormalized,
                    "The restored database came back in a restricted access mode (the backup was taken from one); it was switched to MULTI_USER."));
            }
        }
        catch (Exception exception) when (exception is SqlException or DatabaseProviderException)
        {
            LogFinishingStepFailed(logger, exception, "normalize-access");
        }
    }

    private async Task RestoreMultiUserAsync(
        SqlServerSession? existing,
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        DatabaseRestoreRequest request,
        RestoreSequence sequence,
        RestoreRun run)
    {
        if (existing is not null && await TryMultiUserAsync(existing, request, sequence, run).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            await using var fresh = await SqlServerSession.OpenAsync(connection, credential, logger, CancellationToken.None).ConfigureAwait(false);
            await TryMultiUserAsync(fresh, request, sequence, run).ConfigureAwait(false);
        }
        catch (DatabaseProviderException exception)
        {
            LogFinishingStepFailed(logger, exception, "undo-single-user-connect");
        }
    }

    private async Task<bool> TryMultiUserAsync(SqlServerSession session, DatabaseRestoreRequest request, RestoreSequence sequence, RestoreRun run)
    {
        try
        {
            var current = await SqlServerRestoreTargetReader.ObserveAsync(session, request.DatabaseName, CancellationToken.None).ConfigureAwait(false);

            if (current is null or { State: SqlServerDatabaseState.Restoring } or { UserAccess: SqlServerUserAccess.MultiUser })
            {
                return true;
            }

            await session.ExecuteAsync(sequence.SetMultiUser, settings.AccessChangeTimeout, onInfoMessage: null, CancellationToken.None).ConfigureAwait(false);
            if (run.Before is { UserAccess: not SqlServerUserAccess.MultiUser and not SqlServerUserAccess.Unknown } before)
            {
                run.Warnings.Add(new BackupWarning(SqlServerRestoreWarningCodes.UserAccessChanged,
                    $"The database was in {(before.UserAccess == SqlServerUserAccess.SingleUser ? "SINGLE_USER" : "RESTRICTED_USER")} mode before the restore and is MULTI_USER now."));
            }

            return true;
        }
        catch (Exception exception) when (exception is SqlException or DatabaseProviderException)
        {
            LogFinishingStepFailed(logger, exception, "undo-single-user");
            return false;
        }
    }

    private async Task<(bool Observable, SqlServerObservedDatabase? Database)> ObserveAfterAsync(
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        DatabaseRestoreRequest request,
        RestoreRun run)
    {
        if (run.ConnectFailed)
        {
            return (false, null);
        }

        try
        {
            await using var fresh = await SqlServerSession.OpenAsync(connection, credential, logger, CancellationToken.None).ConfigureAwait(false);
            return (true, await SqlServerRestoreTargetReader.ObserveAsync(fresh, request.DatabaseName, CancellationToken.None).ConfigureAwait(false));
        }
        catch (DatabaseProviderException exception)
        {
            LogFinishingStepFailed(logger, exception, "observe-target");
            return (false, null);
        }
    }

    internal sealed record RestoreSequence(IReadOnlyList<RestoreStepStatement> Steps, string SetSingleUser, string SetMultiUser, SqlServerRestoreFailureInfo? PreCheckFailure);

    internal sealed record RestoreStepStatement(int Ordinal, RestoreBackupKind Kind, string Sql);

    private sealed class RestoreRun
    {
        public RestoreFailure? Failure { get; private set; }
        public bool Cancelled { get; set; }
        public bool ConnectFailed { get; set; }
        public bool AccessChanged { get; set; }
        public bool RestoreIssued { get; set; }
        public bool RestoreSucceeded { get; set; }
        public DateTimeOffset? RestoreStartedAt { get; set; }
        public DateTimeOffset? RestoreFinishedAt { get; set; }
        public SqlServerObservedDatabase? Before { get; set; }
        public List<BackupWarning> Warnings { get; } = [];
        public List<DatabaseRestoreStepOutcome> StepOutcomes { get; } = [];

        public void MarkStep(int ordinal, RestoreBackupKind kind, string outcome, string? failureCode) =>
            StepOutcomes.Add(new DatabaseRestoreStepOutcome(ordinal, kind, outcome, failureCode));

        public void Fail(SqlServerRestoreFailureInfo info, RestoreExecutionStage stage) =>
            Failure ??= new RestoreFailure(info.Kind, stage, info.ReasonCode, info.Message, info.Cause);
    }

    [LoggerMessage(EventId = 42, Level = LogLevel.Warning, Message = "SQL Server restore statement failed: Statement={Statement} SqlErrorNumbers={SqlErrorNumbers}")]
    private static partial void LogStatementFailed(ILogger logger, Exception exception, string statement, string sqlErrorNumbers);

    [LoggerMessage(EventId = 43, Level = LogLevel.Error, Message = "Unexpected failure during a restore: Stage={Stage}")]
    private static partial void LogUnexpectedFailure(ILogger logger, Exception exception, RestoreExecutionStage stage);

    [LoggerMessage(EventId = 44, Level = LogLevel.Warning, Message = "A restore finishing step failed and was reported through the target state instead: Step={Step}")]
    private static partial void LogFinishingStepFailed(ILogger logger, Exception exception, string step);
}
