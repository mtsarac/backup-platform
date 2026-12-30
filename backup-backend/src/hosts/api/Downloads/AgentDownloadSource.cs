using BackupPlatform.Domain.Storage;
using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Downloads;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Downloads;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Domain.Downloads;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Api.Downloads;

public sealed class AgentDownloadSource(IDownloadPlatformStore store, AgentConnectivityQueryService agents, DirectDownloadSignals signals, IReplicaMissingReporter missing, IBackupStorageResolver storage, TimeProvider time) : IAgentDownloadSource
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(60);

    public async Task<Guid?> SelectAgentAsync(TenantId tenantId, BackupReplica replica, CancellationToken cancellationToken)
    {
        bool Eligible(AgentStatusView agent) => agent.Status == AgentOperationalStatus.Online
            && agent.Capabilities?.Capabilities.Any(item => item.Identifier == DownloadTaskTypes.Capability && item.Support == CapabilitySupport.Supported) == true
            && (replica.StorageProvider == StorageProviderTypes.Local || agent.Capabilities.Capabilities.Any(item => item.Identifier == TaskStorageProtocol.DirectCapability && item.Support == CapabilitySupport.Supported));
        if (replica.ExecutionLocation == BackupStorageExecutionLocation.Agent)
        {
            if (replica.OwningAgentId is not { } owner) return null;
            var status = await agents.GetAsync(tenantId, new AgentId(owner), cancellationToken);
            return status is not null && Eligible(status) ? owner : null;
        }
        if (!StorageProviderTypes.AgentTransfer(replica.StorageProvider)) return null;
        return (await agents.ListAsync(tenantId, AgentConnectivityFilter.Online, cancellationToken)).FirstOrDefault(Eligible)?.Agent.Id.Value;
    }

    public async Task<string?> GetUnavailableReasonAsync(TenantId tenantId, BackupReplica replica, CancellationToken cancellationToken) =>
        replica.TenantId == tenantId && await SelectAgentAsync(tenantId, replica, cancellationToken) is not null ? null : DownloadAgentFailureCodes.DirectPathUnavailable;

    public Task<Stream> OpenReadAsync(DownloadSession session, CancellationToken cancellationToken) => throw new DownloadUnavailableException(DownloadAgentFailureCodes.DirectPathUnavailable);
    public Task ReleaseAsync(Guid sessionId, CancellationToken cancellationToken) { signals.Release(sessionId); return Task.CompletedTask; }

    public async Task<DownloadTaskSnapshot?> ClaimAsync(AgentIdentity agent, CancellationToken cancellationToken)
    {
        var sessions = await store.ListPreparingAsync(agent.TenantId, agent.AgentId.Value, cancellationToken);
        if (sessions.Any(session => session.LeaseOwner is not null && session.LeaseExpiresAt > time.GetUtcNow())) return null;
        foreach (var session in sessions)
        {
            if (session.LeaseOwner is not null || await ResolveSourceAsync(agent, session, cancellationToken) is not { } source) continue;
            var (artifact, replica) = source;
            if (replica.VerificationState != "Verified")
            {
                if (session.IsAutomaticReplica && replica.VerificationMethod is BackupReplica.MissingVerificationMethod or BackupReplica.DamagedVerificationMethod)
                    await SwitchOrFailAsync(session, replica.VerificationMethod == BackupReplica.DamagedVerificationMethod
                        ? DownloadAgentFailureCodes.IntegrityMismatch : DownloadAgentFailureCodes.SourceMissing, cancellationToken);
                continue;
            }
            var owner = Guid.NewGuid();
            var claimed = await store.TransitionAsync(session.Id, new DownloadTransition(DownloadState.Preparing, DownloadState.Preparing,
                null, owner.ToString("D"), time.GetUtcNow(), LeaseDuration, ExpectedAgentId: agent.AgentId.Value, ExpectedReplicaId: replica.Id), cancellationToken);
            if (claimed is null) continue;
            return new DownloadTaskSnapshot
            {
                SessionId = claimed.Id, TenantId = claimed.TenantId.Value, ArtifactId = claimed.ArtifactId, ReplicaId = claimed.ReplicaId,
                LeaseToken = owner, LeaseExpiresAt = claimed.LeaseExpiresAt!.Value, StorageProvider = claimed.StorageProvider,
                StorageTarget = claimed.StorageTarget, StorageKey = claimed.Key, SizeBytes = claimed.SizeBytes, Checksum = claimed.Checksum,
                ConnectionId = replica.StorageConnectionId, Decrypt = claimed.Decrypted, SourceChecksum = claimed.Decrypted ? artifact.SourceChecksum : null
            };
        }
        return null;
    }

    public async Task<BackupTaskLeaseResponse?> RenewAsync(AgentIdentity agent, Guid sessionId, Guid leaseToken, CancellationToken cancellationToken)
    {
        var session = await GetFencedAsync(agent, sessionId, leaseToken, cancellationToken);
        if (session is null) return null;
        var renewed = await store.TransitionAsync(sessionId, new DownloadTransition(session.State, session.State,
            session.LeaseOwner, session.LeaseOwner, time.GetUtcNow(), LeaseDuration, session.TransferredBytes), cancellationToken);
        return renewed is null ? null : new BackupTaskLeaseResponse { LeaseExpiresAt = renewed.LeaseExpiresAt!.Value };
    }

    public async Task<DownloadSignal?> SignalAsync(AgentIdentity agent, Guid sessionId, DownloadSignalRequest request, CancellationToken cancellationToken)
    {
        var session = await GetFencedAsync(agent, sessionId, request.LeaseToken, cancellationToken);
        if (session is null) return null;
        if (request.Sdp is null) return new DownloadSignal(signals.Offer(sessionId));
        if (session.State != DownloadState.Preparing || signals.Offer(sessionId) is null || !DirectDownloadSignals.ValidSdp(request.Sdp)) return null;
        var ready = await store.TransitionAsync(sessionId, new DownloadTransition(DownloadState.Preparing, DownloadState.Ready,
            session.LeaseOwner, null, time.GetUtcNow()), cancellationToken);
        if (ready is null) return null;
        var streaming = await store.TransitionAsync(sessionId, new DownloadTransition(DownloadState.Ready, DownloadState.Streaming,
            null, session.LeaseOwner, time.GetUtcNow(), LeaseDuration), cancellationToken);
        return streaming is not null && signals.Answer(sessionId, request.Sdp) ? new DownloadSignal(null) : null;
    }

    public async Task<bool> CompleteAsync(AgentIdentity agent, Guid sessionId, DownloadTaskCompletionRequest request, CancellationToken cancellationToken)
    {
        var session = await GetFencedAsync(agent, sessionId, request.LeaseToken, cancellationToken);
        if (session is null) return false;
        var state = request.Status switch { "Completed" => DownloadState.Completed, "Cancelled" => DownloadState.Cancelled, _ => DownloadState.Failed };
        if (state == DownloadState.Completed)
        {
            var artifact = await store.GetArtifactAsync(agent.TenantId, session.ArtifactId, cancellationToken);
            if (session.State != DownloadState.Streaming || request.TransferredBytes != session.SizeBytes
                || request.Checksum != (session.Decrypted ? artifact?.SourceChecksum : session.Checksum)) return false;
        }
        if (state == DownloadState.Failed && session.State == DownloadState.Preparing && session.IsAutomaticReplica && session.TransferredBytes == 0 &&
            request.FailureCode is DownloadAgentFailureCodes.SourceMissing or DownloadAgentFailureCodes.IntegrityMismatch)
            return await SwitchOrFailAsync(session, request.FailureCode, cancellationToken);
        var completed = await store.TransitionAsync(sessionId, new DownloadTransition(session.State, state,
            session.LeaseOwner, null, time.GetUtcNow(), Bytes: state == DownloadState.Completed ? session.SizeBytes : session.TransferredBytes,
            FailureCode: state == DownloadState.Completed ? null : SafeFailure(request.FailureCode)), cancellationToken);
        if (completed is null) return false;
        signals.Release(sessionId);
        if (state == DownloadState.Failed && request.FailureCode == DownloadAgentFailureCodes.SourceMissing)
            await missing.ReportMissingAsync(session.TenantId, session.ReplicaId, cancellationToken, BackupReplica.MissingVerificationMethod);
        return true;
    }

    private async Task<bool> SwitchOrFailAsync(DownloadSession session, string failureCode, CancellationToken cancellationToken)
    {
        var method = failureCode == DownloadAgentFailureCodes.IntegrityMismatch
            ? BackupReplica.DamagedVerificationMethod : BackupReplica.MissingVerificationMethod;
        await missing.ReportMissingAsync(session.TenantId, session.ReplicaId, CancellationToken.None, method);
        var artifact = await store.GetArtifactAsync(session.TenantId, session.ArtifactId, cancellationToken);
        var candidates = artifact is null
            ? Array.Empty<BackupReplica>()
            : artifact.Replicas
                .Where(replica => replica.Id != session.ReplicaId && replica.TenantId == session.TenantId && replica.ArtifactId == session.ArtifactId &&
                    SoundCopy.IsSound(RestoreSource.From(artifact, replica) with { ArtifactChecksum = session.Checksum, ArtifactSizeBytes = session.SizeBytes }, time.GetUtcNow()))
                .OrderBy(replica => ReplicaRepairSourceEvaluator.GetProviderPriority(replica.StorageProvider))
                .ThenBy(replica => replica.CreatedAt)
                .ToArray();
        foreach (var candidate in candidates)
        {
            if (candidate.ExecutionLocation == BackupStorageExecutionLocation.Agent || StorageProviderTypes.AgentTransfer(candidate.StorageProvider))
            {
                if (await SelectAgentAsync(session.TenantId, candidate, cancellationToken) is not { } nextAgent) continue;
                if (await store.SwitchDirectReplicaAsync(session.Id, session.ReplicaId, session.LeaseOwner, candidate, nextAgent, cancellationToken) is not null) return true;
            }
            else if (candidate.ExecutionLocation == BackupStorageExecutionLocation.Backend &&
                storage.Resolve(session.TenantId, candidate.StorageProvider, candidate.StorageTarget)?.Capabilities.Supports(StorageCapabilityIds.Read) == true &&
                await store.SwitchToBackendReplicaAsync(session.Id, session.ReplicaId, session.LeaseOwner, candidate, cancellationToken) is not null)
            {
                signals.Release(session.Id);
                return true;
            }
        }
        if (await store.TransitionAsync(session.Id, new DownloadTransition(session.State, DownloadState.Failed,
            session.LeaseOwner, null, time.GetUtcNow(), FailureCode: failureCode), cancellationToken) is null) return false;
        signals.Release(session.Id);
        return true;
    }

    public async Task<DownloadSession?> GetFencedAsync(AgentIdentity agent, Guid sessionId, Guid leaseToken, CancellationToken cancellationToken)
    {
        if (sessionId == Guid.Empty || leaseToken == Guid.Empty) return null;
        var session = await store.GetAsync(agent.TenantId, sessionId, cancellationToken);
        if (session is null || session.State is not (DownloadState.Preparing or DownloadState.Streaming) || session.LeaseOwner != leaseToken.ToString("D")
            || !session.IsPinned(time.GetUtcNow())) return null;
        return await ResolveSourceAsync(agent, session, cancellationToken) is { Replica.VerificationState: "Verified" } ? session : null;
    }

    private async Task<(BackupArtifact Artifact, BackupReplica Replica)?> ResolveSourceAsync(AgentIdentity agent, DownloadSession session, CancellationToken cancellationToken)
    {
        if (session.TenantId != agent.TenantId || session.AgentId != agent.AgentId.Value) return null;
        var artifact = await store.GetArtifactAsync(agent.TenantId, session.ArtifactId, cancellationToken);
        var replica = artifact?.Replicas.SingleOrDefault(item => item.Id == session.ReplicaId);
        return artifact is not null && replica is not null && replica.TenantId == session.TenantId && replica.ArtifactId == session.ArtifactId
            && (StorageProviderTypes.AgentTransfer(replica.StorageProvider) || replica.OwningAgentId == session.AgentId && replica.ExecutionLocation == BackupStorageExecutionLocation.Agent)
            && replica.Status is not (BackupReplicaStatus.Deleting or BackupReplicaStatus.Deleted)
            && replica.StorageProvider == session.StorageProvider
            && replica.StorageTarget == session.StorageTarget && replica.Key == session.Key && replica.Checksum == session.Checksum
            && replica.SizeBytes == session.SizeBytes && artifact.ArtifactChecksum == session.Checksum && artifact.SizeBytes == session.SizeBytes
            && replica.ChecksumAlgorithm == "sha256" && artifact.ChecksumAlgorithm == "sha256" ? (artifact, replica) : null;
    }

    private static string SafeFailure(string? failure) => failure switch
    {
        DownloadAgentFailureCodes.InvalidConfiguration or DownloadAgentFailureCodes.SourceMissing or DownloadAgentFailureCodes.SourceInaccessible
            or DownloadAgentFailureCodes.IntegrityMismatch or DownloadAgentFailureCodes.AgentUnavailable or DownloadAgentFailureCodes.Cancelled
            or DownloadAgentFailureCodes.DirectPathUnavailable or DownloadAgentFailureCodes.ResultRefused
            or DownloadAgentFailureCodes.ResultNotAccepted => failure,
        _ => DownloadAgentFailureCodes.InternalError
    };
}
