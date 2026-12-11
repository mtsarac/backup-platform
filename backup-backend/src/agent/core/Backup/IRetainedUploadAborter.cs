namespace BackupPlatform.Agent.Core.Backup;

public interface IRetainedUploadAborter
{
    Task AbortAsync(Guid attemptId, RetainedUpload upload, CancellationToken cancellationToken);
}
