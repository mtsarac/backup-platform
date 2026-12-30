using BackupPlatform.Contracts.Storage;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Smb;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Agent.Host.Storage;

public sealed class SmbCapacityProbeExecutor(SmbNetworkOptions network, ILogger<SmbCapacityProbeExecutor>? logger = null) : IStorageCapacityProbeExecutor
{
    public string ProviderType => "smb";

    public async Task<CapacityProbeTaskResult> ProbeAsync(CapacityProbeTaskRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var host = request.Configuration.GetValueOrDefault("host");
        var share = request.Configuration.GetValueOrDefault("share");
        var username = request.Configuration.GetValueOrDefault("username");
        var password = request.Secret?.GetValueOrDefault("password");
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(share) || string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            return CapacityProbeTaskResult.Failure(request.TaskId, request.ConnectionId, CapacityProbeFailureCodes.InvalidConfiguration, "The SMB capacity probe configuration is incomplete.");
        try
        {
            var options = new SmbStorageOptions(host, share, request.Configuration.GetValueOrDefault("folder"), request.TenantId, request.ConnectionId).Validate();
            var provider = new SmbStorageProvider(options,
                _ => ValueTask.FromResult(new SmbCredential(username, password, request.Secret?.GetValueOrDefault("domain"))), network);
            var capacity = await provider.GetCapacityAsync(cancellationToken).ConfigureAwait(false);
            return CapacityProbeTaskResult.Success(request.TaskId, request.ConnectionId, capacity.TotalBytes, capacity.UsedBytes, capacity.FreeBytes);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (StorageException exception)
        {
            logger?.LogWarning("SMB capacity probe failed for connection {ConnectionId} ({Kind}).", request.ConnectionId, exception.Kind);
            var code = exception.Kind switch
            {
                StorageFailureKind.AuthenticationFailed => CapacityProbeFailureCodes.AuthenticationFailed,
                StorageFailureKind.InvalidConfiguration => CapacityProbeFailureCodes.InvalidConfiguration,
                StorageFailureKind.NotFound or StorageFailureKind.ShareNotFound => CapacityProbeFailureCodes.TargetNotFound,
                StorageFailureKind.NetworkUnavailable or StorageFailureKind.Timeout or StorageFailureKind.UnsupportedSecurity => CapacityProbeFailureCodes.ConnectionFailed,
                _ => CapacityProbeFailureCodes.CapacityUnavailable
            };
            return CapacityProbeTaskResult.Failure(request.TaskId, request.ConnectionId, code);
        }
        catch (Exception exception)
        {
            logger?.LogWarning("SMB capacity probe failed for connection {ConnectionId} ({ExceptionType}).", request.ConnectionId, exception.GetType().Name);
            return CapacityProbeTaskResult.Failure(request.TaskId, request.ConnectionId, CapacityProbeFailureCodes.CapacityUnavailable);
        }
    }
}
