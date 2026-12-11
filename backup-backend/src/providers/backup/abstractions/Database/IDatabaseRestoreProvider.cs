namespace BackupPlatform.BackupProviders.Abstractions.Database;

public interface IDatabaseRestoreProvider
{
    DatabaseEngineId Engine { get; }

    Task<BackupPreCheckReport> PreCheckRestoreAsync(
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        RestorePreCheckRequest request,
        CancellationToken cancellationToken);

    Task<RestoreInspectionResult> InspectBackupAsync(
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        RestoreInspectionRequest request,
        CancellationToken cancellationToken);

    Task<RestorePlanResult> PlanRestoreAsync(
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        RestorePlanRequest request,
        CancellationToken cancellationToken);

    Task<DatabaseRestoreResult> ExecuteRestoreAsync(
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        DatabaseRestoreRequest request,
        IProgress<RestoreProgress>? progress,
        CancellationToken cancellationToken);
}
