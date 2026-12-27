using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Backups;

public static class BackupDestinationStates
{
    public const string Verified = "Verified";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";
    public const string NotAttempted = "NotAttempted";
    public const string NotRun = "NotRun";
    public const string Succeeded = "Succeeded";

    internal static bool IsState(string? value) => value is Verified or Failed or Cancelled;
    internal static bool IsUpload(string? value) => value is Succeeded or Failed or NotAttempted;
    internal static bool IsVerification(string? value) => value is Verified or Failed or NotRun;
}

public sealed class BackupDestinationOutcome : ITenantOwned
{
    private BackupDestinationOutcome() { TenantId = null!; StorageProvider = null!; State = null!; Upload = null!; Verification = null!; }

    public BackupDestinationOutcome(Guid id, TenantId tenantId, Guid runId, Guid attemptId, string storageProvider, Guid storageConnectionId, bool isPrimary,
        BackupStorageExecutionLocation executionLocation, string state, string upload, string verification, string? failureCode, string? key,
        bool objectMayRemain, DateTimeOffset startedAt, DateTimeOffset completedAt, Guid? replicaId)
    {
        BackupGuard.Id(id);
        BackupGuard.Id(runId);
        BackupGuard.Id(attemptId);
        BackupGuard.Id(storageConnectionId);
        ArgumentNullException.ThrowIfNull(tenantId);
        BackupGuard.Reference(storageProvider);
        if (!BackupDestinationStates.IsState(state) || !BackupDestinationStates.IsUpload(upload) || !BackupDestinationStates.IsVerification(verification) ||
            !Enum.IsDefined(executionLocation) || completedAt < startedAt)
            throw new ArgumentException("Invalid destination outcome.");
        if (failureCode is not null) BackupGuard.Reference(failureCode);
        if (key is not null) BackupGuard.RelativeKey(key);
        var verified = state == BackupDestinationStates.Verified;
        if (verified != (upload == BackupDestinationStates.Succeeded && verification == BackupDestinationStates.Verified && failureCode is null && key is not null && replicaId is not null) ||
            verified && objectMayRemain ||
            !verified && (failureCode is null || replicaId is not null || verification == BackupDestinationStates.Verified) ||
            objectMayRemain && (key is null || upload != BackupDestinationStates.Succeeded) ||
            state == BackupDestinationStates.Cancelled && failureCode != BackupFailureCodes.Cancelled)
            throw new ArgumentException("Inconsistent destination outcome.");
        Id = id;
        TenantId = tenantId;
        RunId = runId;
        AttemptId = attemptId;
        StorageProvider = storageProvider;
        StorageConnectionId = storageConnectionId;
        IsPrimary = isPrimary;
        ExecutionLocation = executionLocation;
        State = state;
        Upload = upload;
        Verification = verification;
        FailureCode = failureCode;
        Key = key;
        ObjectMayRemain = objectMayRemain;
        StartedAt = BackupGuard.Timestamp(startedAt);
        CompletedAt = BackupGuard.Timestamp(completedAt);
        ReplicaId = replicaId;
    }

    public Guid Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public Guid RunId { get; private set; }
    public Guid AttemptId { get; private set; }
    public string StorageProvider { get; private set; }
    public Guid StorageConnectionId { get; private set; }
    public bool IsPrimary { get; private set; }
    public BackupStorageExecutionLocation ExecutionLocation { get; private set; }
    public string State { get; private set; }
    public string Upload { get; private set; }
    public string Verification { get; private set; }
    public string? FailureCode { get; private set; }
    public string? Key { get; private set; }
    public bool ObjectMayRemain { get; private set; }
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset CompletedAt { get; private set; }
    public Guid? ReplicaId { get; private set; }

    public bool IsVerified => State == BackupDestinationStates.Verified;

    internal bool SameResult(BackupDestinationOutcome other) => StorageProvider == other.StorageProvider && StorageConnectionId == other.StorageConnectionId &&
        IsPrimary == other.IsPrimary && ExecutionLocation == other.ExecutionLocation && State == other.State && Upload == other.Upload &&
        Verification == other.Verification && FailureCode == other.FailureCode && Key == other.Key && ObjectMayRemain == other.ObjectMayRemain &&
        StartedAt == other.StartedAt && CompletedAt == other.CompletedAt;
}

public static class BackupReplicationStatuses
{
    public const string Healthy = "Healthy";
    public const string Degraded = "Degraded";
    public const string InsufficientReplicas = "InsufficientReplicas";
    public const string Unavailable = "Unavailable";
}

public sealed record BackupDestinationHealth(
    string StorageProvider, Guid? StorageConnectionId, bool IsPrimary, string State, string? FailureCode, bool ObjectMayRemain, Guid? ReplicaId, string? ReplicaStatus);

public sealed record BackupReplicationHealth(
    int RequiredVerifiedReplicas, int VerifiedReplicas, int DestinationCount, string Status, bool PolicySatisfied, IReadOnlyList<BackupDestinationHealth> Destinations);

public static class BackupReplicationEvaluator
{
    public static bool MeetsThreeTwoOne(IEnumerable<(string? MediaClass, string? Site, bool OffsiteVerified)> verifiedCopies, string? sourceSite)
    {
        var copies = verifiedCopies.ToArray();
        return copies.Length >= 3 && copies.Where(d => d.MediaClass is not null).Select(d => d.MediaClass).Distinct().Count() >= 2
            && sourceSite is not null && copies.Any(d => d.OffsiteVerified && d.Site is not null && d.Site != sourceSite);
    }
    public static string StatusOf(int required, int verified, int total) =>
        verified <= 0 ? BackupReplicationStatuses.Unavailable
        : verified < required ? BackupReplicationStatuses.InsufficientReplicas
        : verified >= total ? BackupReplicationStatuses.Healthy
        : BackupReplicationStatuses.Degraded;

    public static BackupReplicationHealth ForArtifact(int required, int total, IEnumerable<BackupReplica> replicas)
    {
        var required1 = Math.Max(1, required);
        var total1 = Math.Max(total, required1);
        var verified = replicas.Where(IsUsableVerified).Select(replica => (replica.StorageProvider, replica.StorageConnectionId)).Distinct().Count();
        return new(required1, verified, total1, StatusOf(required1, verified, total1), verified >= required1, []);
    }

    public static BackupReplicationHealth ForArtifact(BackupConfiguration snapshot, IEnumerable<BackupReplica> replicas)
    {
        var usable = replicas.Where(IsUsableVerified).ToArray();
        var health = ForArtifact(snapshot.RequiredVerifiedReplicaCount, snapshot.Destinations.Count, usable) with
        {
            Destinations = [.. snapshot.Destinations.Select(destination => ArtifactDestination(destination, replicas))]
        };
        return ApplyPolicy(snapshot, health, destination => usable.Any(replica => replica.StorageProvider == destination.StorageProvider
            && replica.StorageConnectionId == destination.StorageConnectionId));
    }

    private static BackupDestinationHealth ArtifactDestination(BackupDestination destination, IEnumerable<BackupReplica> replicas)
    {
        var held = replicas.Where(replica => replica.StorageProvider == destination.StorageProvider
            && (destination.StorageConnectionId is null || replica.StorageConnectionId == destination.StorageConnectionId)).ToArray();
        var copy = held.FirstOrDefault(IsUsableVerified) ?? held.FirstOrDefault();
        var state = copy is null ? BackupDestinationStates.NotAttempted : IsUsableVerified(copy) ? BackupDestinationStates.Verified
            : copy.VerificationMethod is BackupReplica.MissingVerificationMethod or BackupReplica.DamagedVerificationMethod ? BackupDestinationStates.Failed : "Deleted";
        return new(destination.StorageProvider, destination.StorageConnectionId ?? copy?.StorageConnectionId, destination.IsPrimary, state, null, false, copy?.Id, copy?.Status.ToString());
    }

    private static BackupReplicationHealth ApplyPolicy(BackupConfiguration snapshot, BackupReplicationHealth health, Func<BackupDestination, bool> verified)
    {
        if (!snapshot.EnforceThreeTwoOne) return health;
        var copies = snapshot.Destinations.Where(verified).ToArray();
        var satisfied = health.PolicySatisfied && MeetsThreeTwoOne(copies.Select(d => (d.MediaClass, d.Site, d.OffsiteVerified)), snapshot.SourceSite);
        return health with { PolicySatisfied = satisfied,
            Status = !satisfied && health.Status == BackupReplicationStatuses.Healthy ? BackupReplicationStatuses.Degraded : health.Status };
    }

    public static BackupReplicationHealth? ForAttempt(BackupConfiguration snapshot, BackupRunAttempt attempt)
    {
        if (!attempt.IsTerminal || (attempt.Artifacts.Count == 0 && attempt.DestinationOutcomes.Count == 0)) return null;
        var replicas = attempt.Artifacts.SelectMany(artifact => artifact.Replicas).ToArray();
        var destinations = snapshot.Destinations.Select(destination =>
        {
            bool Matches(string provider, Guid? connection) =>
                provider == destination.StorageProvider && (destination.StorageConnectionId is null || connection == destination.StorageConnectionId);
            var verifiedReplica = replicas.FirstOrDefault(replica => IsUsableVerified(replica) && Matches(replica.StorageProvider, replica.StorageConnectionId))
                ?? replicas.FirstOrDefault(replica => (replica.VerificationState == "Verified" || replica.VerificationMethod is BackupReplica.MissingVerificationMethod or BackupReplica.DamagedVerificationMethod) && Matches(replica.StorageProvider, replica.StorageConnectionId));
            var outcome = attempt.DestinationOutcomes.FirstOrDefault(candidate => Matches(candidate.StorageProvider, candidate.StorageConnectionId));
            string state;
            if (verifiedReplica is not null) state = IsUsableVerified(verifiedReplica) ? BackupDestinationStates.Verified : "Deleted";
            else if (outcome is not null) state = outcome.State;
            else state = BackupDestinationStates.NotAttempted;
            return new BackupDestinationHealth(destination.StorageProvider, destination.StorageConnectionId ?? outcome?.StorageConnectionId ?? verifiedReplica?.StorageConnectionId,
                destination.IsPrimary, state, outcome?.FailureCode,
                outcome?.ObjectMayRemain ?? false, verifiedReplica?.Id, verifiedReplica?.Status.ToString());
        }).ToArray();
        var required = Math.Max(1, snapshot.RequiredVerifiedReplicaCount);
        var verified = destinations.Count(destination => destination.State == BackupDestinationStates.Verified);
        var health = new BackupReplicationHealth(required, verified, destinations.Length, StatusOf(required, verified, destinations.Length), verified >= required, destinations);
        return ApplyPolicy(snapshot, health, destination => destinations.Any(copy => copy.StorageProvider == destination.StorageProvider
            && copy.StorageConnectionId == destination.StorageConnectionId && copy.State == BackupDestinationStates.Verified));
    }

    private static bool IsUsableVerified(BackupReplica replica) => replica.VerificationState == "Verified" && replica.IsUsable;
}
