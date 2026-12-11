using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Agent.Core.Backup;

public interface IUploadBandwidth
{
    Task<IUploadBandwidthSession> BeginAsync(StorageTopology destination, CancellationToken cancellationToken);
}

public interface IUploadBandwidthSession : IAsyncDisposable
{
    CancellationToken TimeRulePauseToken => default;

    Stream Wrap(Stream source);

    TimeSpan DeadlineAllowance(long sizeBytes);
}
