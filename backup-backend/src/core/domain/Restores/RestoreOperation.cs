using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Restores;

public sealed class RestoreOperation : ITenantOwned
{
    public const int MaxResultJsonLength = 256 * 1024;
    private static readonly HashSet<string> SystemDatabases = new(StringComparer.OrdinalIgnoreCase) { "master", "model", "msdb", "tempdb", "mssqlsystemresource" };

    private readonly List<RestoreReplicaPin> _pins = [];
    private readonly List<RestoreAttempt> _attempts = [];
    private readonly List<RestorePart> _parts = [];
    private IReadOnlyList<RestoreReplicaPin>? _pinView;
    private IReadOnlyList<RestoreAttempt>? _attemptView;
    private IReadOnlyList<RestorePart>? _partView;

    private RestoreOperation()
    {
        TenantId = null!; AgentId = null!; Target = null!; DatabaseName = null!; Options = null!; IdempotencyKey = null!; RequestFingerprint = null!; Cleanup = RestoreCleanup.None;
    }

    public RestoreOperation(Guid id, TenantId tenantId, Guid artifactId, Guid replicaId, RestoreSourceAccess sourceAccess, AgentId agentId,
        RestoreTarget target, string databaseName, RestoreMode mode, bool overwriteConfirmed, RestoreOptions? options, string idempotencyKey,
        string requestFingerprint, Guid? requestedByUserId, DateTimeOffset createdAt, RestorePurpose purpose = RestorePurpose.Execution, Guid? precheckId = null,
        string engine = DatabaseEngines.MsSql, DateTimeOffset? requestedTargetTime = null, DateTimeOffset? effectiveTargetTime = null, Guid? chainId = null)
    {
        BackupGuard.Id(id);
        BackupGuard.Id(artifactId);
        BackupGuard.Id(replicaId);
        ArgumentNullException.ThrowIfNull(tenantId);
        ArgumentNullException.ThrowIfNull(agentId);
        ArgumentNullException.ThrowIfNull(target);
        BackupGuard.Text(idempotencyKey, 128);
        BackupGuard.Text(requestFingerprint, 128);
        if (!Enum.IsDefined(mode)) throw new ArgumentException("Unknown restore mode.");
        if (!Enum.IsDefined(sourceAccess)) throw new ArgumentException("Unknown source access.");
        if (!Enum.IsDefined(purpose)) throw new ArgumentException("Unknown restore purpose.");
        if (purpose == RestorePurpose.Verification)
        {
            ValidateDatabaseName(databaseName, engine, verification: true);
            if (mode != RestoreMode.NewDatabase) throw new ArgumentException("A verification only creates a new disposable database.");
        }
        else if (purpose != RestorePurpose.Discovery) ValidateDatabaseName(databaseName, engine);
        else if (databaseName != string.Empty) throw new ArgumentException("Discovery has no target database.");
        if (purpose == RestorePurpose.Execution && mode == RestoreMode.ReplaceExistingDatabase && !overwriteConfirmed)
            throw new ArgumentException("Replacing an existing database requires explicit confirmation.");
        if (mode == RestoreMode.NewDatabase && overwriteConfirmed)
            throw new ArgumentException("Only a replace restore can confirm an overwrite.");
        if (purpose != RestorePurpose.Execution && overwriteConfirmed)
            throw new ArgumentException("Read-only preparation cannot acknowledge an overwrite.");
        Purpose = purpose;
        Cleanup = purpose == RestorePurpose.Verification ? RestoreCleanup.ForVerification(databaseName) : RestoreCleanup.None;
        PrecheckId = precheckId;
        Id = id;
        TenantId = tenantId;
        ArtifactId = artifactId;
        ReplicaId = replicaId;
        SourceAccess = sourceAccess;
        AgentId = agentId;
        Target = target.Validate() with { };
        DatabaseName = databaseName;
        Mode = mode;
        OverwritePolicy = mode == RestoreMode.ReplaceExistingDatabase ? RestoreOverwritePolicy.ReplaceExisting : RestoreOverwritePolicy.Forbidden;
        Options = options ?? RestoreOptions.Default;
        if (engine == DatabaseEngines.FileSystem)
        {
            if (Target.Host != "localhost" || Target.Port is not null || !Target.IntegratedSecurity || Target.DatabaseCredentialReference is not null || Options.TerminateActiveConnections)
                throw new ArgumentException("File restores require a local source reference without database session options.");
            Options.Files?.Validate();
        }
        else if (Options.Files is not null) throw new ArgumentException("File restore options do not apply to database restores.");
        IdempotencyKey = idempotencyKey;
        RequestFingerprint = requestFingerprint;
        RequestedByUserId = requestedByUserId;
        CreatedAt = BackupGuard.Timestamp(createdAt);
        Status = RestoreStatus.Pending;
        _pins.Add(new RestoreReplicaPin(Guid.NewGuid(), tenantId, id, 1, replicaId, createdAt));
        RequestedTargetTime = requestedTargetTime is { } requested ? BackupGuard.Timestamp(requested) : null;
        EffectiveTargetTime = effectiveTargetTime is { } effective ? BackupGuard.Timestamp(effective) : null;
        if (chainId == Guid.Empty) throw new ArgumentException("A chain reference is nonempty.");
        ChainId = chainId;
    }

    public Guid Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public RestorePurpose Purpose { get; private set; }
    public Guid? PrecheckId { get; private set; }
    public Guid ArtifactId { get; private set; }
    public Guid ReplicaId { get; private set; }
    public RestoreSourceAccess SourceAccess { get; private set; }
    public AgentId AgentId { get; private set; }
    public RestoreTarget Target { get; private set; }
    public string DatabaseName { get; private set; }
    public RestoreMode Mode { get; private set; }
    public RestoreOverwritePolicy OverwritePolicy { get; private set; }
    public RestoreOptions Options { get; private set; }
    public string IdempotencyKey { get; private set; }
    public string RequestFingerprint { get; private set; }
    public Guid? RequestedByUserId { get; private set; }
    public RestoreStatus Status { get; private set; }
    public int CurrentAttemptNumber { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public DateTimeOffset? CancellationRequestedAt { get; private set; }
    public string? FailureCode { get; private set; }
    public RestoreTargetState? TargetState { get; private set; }
    public string? ResultJson { get; private set; }
    public IReadOnlyList<RestoreReplicaPin> Pins => _pinView ??= _pins.AsReadOnly();
    public bool PinsAreActive => _pins.Count > 0 && _pins.All(pin => pin.IsActive);
    public RestoreCleanup Cleanup { get; private set; }
    public IReadOnlyList<RestoreAttempt> Attempts => _attemptView ??= _attempts.AsReadOnly();
    public IReadOnlyList<RestorePart> Parts => _partView ??= _parts.AsReadOnly();
    public DateTimeOffset? RequestedTargetTime { get; private set; }
    public DateTimeOffset? EffectiveTargetTime { get; private set; }
    public Guid? ChainId { get; private set; }
    public RestoreAttempt CurrentAttempt => _attempts.Single(attempt => attempt.Number == CurrentAttemptNumber);
    public bool IsTerminal => Status is RestoreStatus.Succeeded or RestoreStatus.Failed or RestoreStatus.Cancelled or RestoreStatus.AgentLost;
    public bool IsActive => !IsTerminal;

    public static void ValidateDatabaseName(string? name, string engine = DatabaseEngines.MsSql, bool verification = false)
    {
        ValidateDatabaseNameSyntax(name);
        if (engine == DatabaseEngines.FileSystem)
        {
            if (verification) throw new ArgumentException("Database verification is not supported for file sources.");
            BackupGuard.Reference(name!);
            return;
        }
        if (verification ? !PlatformDatabaseNames.IsVerification(name) : PlatformDatabaseNames.IsReserved(name))
            throw new ArgumentException("This database name is reserved for the platform.");
        if (engine == DatabaseEngines.MsSql && SystemDatabases.Contains(name!)) throw new ArgumentException("A system database cannot be a restore target.");
        if (engine == "postgres" && (System.Text.Encoding.UTF8.GetByteCount(name!) > 63 ||
            name!.Equals("postgres", StringComparison.OrdinalIgnoreCase) || name.Equals("template0", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("template1", StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("Invalid PostgreSQL target database name.");
        if (engine is not (DatabaseEngines.MsSql or DatabaseEngines.PostgreSql)) throw new ArgumentException("Unknown database engine.");
    }

    public static void ValidateDatabaseNameSyntax(string? name)
    {
        if (name is null || name.Length is < 1 or > 128 || name.Any(char.IsControl) || name != name.Trim())
            throw new ArgumentException("Invalid target database name.");
    }

    public RestoreAttempt QueueFirstAttempt(Guid attemptId, DateTimeOffset now)
    {
        if (CurrentAttemptNumber != 0) throw new InvalidOperationException("The restore already has its first attempt.");
        var attempt = new RestoreAttempt(attemptId, TenantId, Id, AgentId, 1, now);
        _attempts.Add(attempt);
        CurrentAttemptNumber = 1;
        return attempt;
    }

    public RestorePart QueuePart(Guid partId, string backupType, DateTimeOffset now, decimal? firstLsn = null, decimal? lastLsn = null, Guid? artifactId = null, Guid? replicaId = null)
    {
        if (IsTerminal) throw new InvalidOperationException("A terminal restore cannot take a part.");
        var ordinal = _parts.Count == 0 ? 1 : _parts.Max(part => part.Ordinal) + 1;
        var part = new RestorePart(partId, TenantId, Id, ordinal, artifactId ?? ArtifactId, replicaId ?? ReplicaId, backupType, now, firstLsn, lastLsn);
        _parts.Add(part);
        return part;
    }

    public RestoreReplicaPin PinReplica(Guid replicaId, DateTimeOffset now)
    {
        if (IsTerminal || Status != RestoreStatus.Pending) throw new InvalidOperationException("Only a pending restore can take a pin.");
        var pin = new RestoreReplicaPin(Guid.NewGuid(), TenantId, Id, _pins.Count + 1, replicaId, now);
        _pins.Add(pin);
        return pin;
    }

    public RestoreReadSource? ReadSource(Guid artifactId)
    {
        if (_parts.Count == 0) return artifactId == ArtifactId ? new RestoreReadSource(1, ArtifactId, ReplicaId) : null;
        return _parts.SingleOrDefault(part => part.ArtifactId == artifactId) is { } part
            ? new RestoreReadSource(part.Ordinal, part.ArtifactId, part.ReplicaId)
            : null;
    }

    public bool SwitchReplica(BackupReplica newReplica, RestoreSourceAccess access, int ordinal = 1)
    {
        var pin = _pins.SingleOrDefault(pin => pin.Ordinal == ordinal);
        var part = _parts.SingleOrDefault(part => part.Ordinal == ordinal);
        if (IsTerminal || Status != RestoreStatus.Pending || pin is null || !pin.IsActive || CancellationRequestedAt is not null) return false;
        if (newReplica.TenantId != TenantId || newReplica.ArtifactId != (part?.ArtifactId ?? ArtifactId)) return false;
        if (ordinal == 1)
        {
            ReplicaId = newReplica.Id;
            SourceAccess = access;
        }
        pin.SwitchReplica(newReplica.Id);
        foreach (var pending in _parts.Where(pending => pending.Ordinal == ordinal && !pending.IsTerminal)) pending.SwitchReplica(newReplica.Id);
        return true;
    }

    public void Claim(Guid token, DateTimeOffset now, TimeSpan duration)
    {
        if (Status != RestoreStatus.Pending) throw new InvalidOperationException("Only a pending restore can be claimed.");
        CurrentAttempt.Claim(token, now, duration);
        Status = RestoreStatus.Leased;
    }

    public void Start(Guid token, DateTimeOffset now, string software, string protocol, string platform)
    {
        CurrentAttempt.Start(token, now, software, protocol, platform);
        Status = RestoreStatus.Running;
        StartedAt ??= now;
    }

    public void Renew(Guid token, DateTimeOffset now, TimeSpan duration) => CurrentAttempt.Renew(token, now, duration);

    public void Progress(Guid token, DateTimeOffset now, string stage, double? percent) => CurrentAttempt.Progress(token, now, stage, percent);

    public void Complete(Guid token, DateTimeOffset now, RestoreCompletion completion)
    {
        ArgumentNullException.ThrowIfNull(completion);
        var attempt = CurrentAttempt;
        if (attempt.IsTerminal && !string.Equals(ResultJson, completion.ResultJson, StringComparison.Ordinal))
            throw new InvalidOperationException("Terminal outcome is immutable.");
        if (!attempt.Complete(token, now, completion)) return;
        if (Purpose != RestorePurpose.Execution && completion.TargetState != RestoreTargetState.NotModified)
            throw new InvalidOperationException("Read-only preparation cannot change the target.");
        if (Purpose == RestorePurpose.Execution && completion.Status == RestoreStatus.Succeeded && completion.TargetState != RestoreTargetState.Online)
            throw new InvalidOperationException("An execution must leave the restored database online.");
        if (completion.RetainedDatabaseName is not null && (Purpose != RestorePurpose.Execution || Mode != RestoreMode.ReplaceExistingDatabase || completion.Status != RestoreStatus.Succeeded))
            throw new InvalidOperationException("Only a successful replace restore retains a rollback database.");
        ValidatePartReports(completion);
        EndTerminal(attempt.Status, attempt.FailureCode, attempt.TargetState!.Value, completion.ResultJson, now, completion.TemporaryDatabaseRemoved, completion.RetainedDatabaseName, completion.PartReports);
    }

    private void ValidatePartReports(RestoreCompletion completion)
    {
        var ordinals = _parts.Select(part => part.Ordinal).ToHashSet();
        var seen = new HashSet<int>();
        foreach (var report in completion.PartReports)
        {
            if (!report.IsTerminal) throw new InvalidOperationException("A part report needs a terminal outcome.");
            if (!seen.Add(report.Ordinal) || !ordinals.Contains(report.Ordinal)) throw new InvalidOperationException("A part report names an unknown or repeated part.");
            if (completion.Status == RestoreStatus.Succeeded && report.Outcome != RestorePartOutcome.Applied)
                throw new InvalidOperationException("A successful restore cannot report an unapplied part.");
        }
        if (completion.Status == RestoreStatus.Succeeded && completion.PartReports.Count > 0 && seen.Count != _parts.Count)
            throw new InvalidOperationException("A successful restore reports every part.");
    }

    public void RequestCancellation(DateTimeOffset now)
    {
        if (IsTerminal || CancellationRequestedAt.HasValue) return;
        CancellationRequestedAt = BackupGuard.Timestamp(now);
        if (Status != RestoreStatus.Pending) return;
        CurrentAttempt.CancelPending(now, RestoreFailureCodes.Cancelled);
        EndTerminal(RestoreStatus.Cancelled, RestoreFailureCodes.Cancelled, RestoreTargetState.NotModified, null, now);
    }

    public bool Expire(DateTimeOffset now)
    {
        var attempt = CurrentAttempt;
        if (!attempt.Expire(now, Purpose)) return false;
        EndTerminal(RestoreStatus.AgentLost, RestoreFailureCodes.AgentLost, attempt.TargetState!.Value, null, now, temporaryDatabaseRemoved: false);
        return true;
    }

    public bool ExpireUnclaimed(DateTimeOffset now, TimeSpan maximumWait)
    {
        if (Status != RestoreStatus.Pending || CreatedAt + maximumWait > now) return false;
        CurrentAttempt.CancelPending(now, RestoreFailureCodes.NotClaimed);
        EndTerminal(RestoreStatus.Cancelled, RestoreFailureCodes.NotClaimed, RestoreTargetState.NotModified, null, now);
        return true;
    }

    private void EndTerminal(RestoreStatus status, string? failureCode, RestoreTargetState targetState, string? resultJson, DateTimeOffset now,
        bool temporaryDatabaseRemoved = true, string? retainedDatabaseName = null, IReadOnlyList<RestorePartReport>? partReports = null)
    {
        Status = status;
        FailureCode = failureCode;
        TargetState = targetState;
        ResultJson = resultJson;
        CompletedAt = BackupGuard.Timestamp(now);
        foreach (var pin in _pins) pin.Release(now);
        var partOutcome = status switch
        {
            RestoreStatus.Succeeded => RestorePartOutcome.Applied,
            RestoreStatus.Cancelled => RestorePartOutcome.Cancelled,
            _ => RestorePartOutcome.Failed
        };
        var reported = partReports?.ToDictionary(report => report.Ordinal) ?? [];
        foreach (var part in _parts.Where(part => !part.IsTerminal))
            part.Finish(reported.TryGetValue(part.Ordinal, out var report) ? report.Outcome : partOutcome, now);
        Cleanup = retainedDatabaseName is not null ? RestoreCleanup.Retain(retainedDatabaseName, now) : Cleanup.Ended(temporaryDatabaseRemoved, now);
    }

    public bool RequestCleanup(DateTimeOffset now, Guid? userId)
    {
        if (!IsTerminal || !Cleanup.TryRequest(now, userId, out var next)) return false;
        Cleanup = next;
        return true;
    }

    public bool TryLeaseCleanup(Guid token, DateTimeOffset now, TimeSpan duration)
    {
        if (!IsTerminal || !Cleanup.CanLease(now)) return false;
        Cleanup = Cleanup.Leased(token, now, duration);
        return true;
    }

    public void ReportCleanup(Guid token, bool removed, string? failureCode, DateTimeOffset now) => Cleanup = Cleanup.Reported(token, removed, failureCode, now);
}

public sealed record RestoreReadSource(int Ordinal, Guid ArtifactId, Guid ReplicaId);
