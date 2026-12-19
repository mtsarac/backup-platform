using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Backups;

public sealed class BackupJob : ITenantOwned
{
    private BackupJob() { TenantId = null!; AgentId = null!; Name = null!; Configuration = null!; RetryPolicy = null!; RetentionPolicy = null!; }
    public BackupJob(Guid id, TenantId tenantId, string name, AgentId agentId, BackupConfiguration configuration, DateTimeOffset createdAt,
        BackupRetryPolicy? retryPolicy = null, BackupOverlapPolicy overlapPolicy = BackupOverlapPolicy.Skip, BackupSchedule? schedule = null,
        BackupRetentionPolicy? retentionPolicy = null, string backupType = BackupTypes.Full)
    {
        BackupGuard.Id(id);
        ArgumentNullException.ThrowIfNull(tenantId);
        ArgumentNullException.ThrowIfNull(agentId);
        BackupGuard.Text(name, 200);
        if (!BackupTypes.IsKnown(backupType)) throw new ArgumentException("Unknown backup type.", nameof(backupType));
        if (!Enum.IsDefined(overlapPolicy)) throw new ArgumentException("Unknown overlap policy.");
        Id = id;
        TenantId = tenantId;
        AgentId = agentId;
        Name = name.Trim();
        Configuration = configuration.ValidateForSave() with { };
        RetryPolicy = (retryPolicy ?? BackupRetryPolicy.Default).Validate();
        RetentionPolicy = (retentionPolicy ?? BackupRetentionPolicy.Default).Validate();
        OverlapPolicy = overlapPolicy;
        BackupType = backupType;
        Schedule = schedule;
        CreatedAt = createdAt;
        Enabled = true;
    }
    public Guid Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public AgentId AgentId { get; private set; }
    public string Name { get; private set; }
    public string BackupType { get; private set; } = BackupTypes.Full;
    public BackupConfiguration Configuration { get; private set; }
    public BackupRetryPolicy RetryPolicy { get; private set; }
    public BackupRetentionPolicy RetentionPolicy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public bool Enabled { get; private set; }
    public DateTimeOffset? ArchivedAt { get; private set; }
    public bool IsArchived => ArchivedAt is not null;
    public BackupOverlapPolicy OverlapPolicy { get; private set; }
    public BackupSchedule? Schedule { get; private set; }

    public bool IsScheduled => Enabled && Schedule is { Enabled: true };

    public string? IdempotencyKey { get; private set; }
    public string? RequestFingerprint { get; private set; }

    public void RecordCreationRequest(string idempotencyKey, string requestFingerprint)
    {
        BackupGuard.Text(idempotencyKey, 128);
        if (requestFingerprint.Length != 64) throw new ArgumentException("A request fingerprint is a SHA-256 digest.", nameof(requestFingerprint));
        IdempotencyKey = idempotencyKey;
        RequestFingerprint = requestFingerprint;
    }

    public void Archive(DateTimeOffset now)
    {
        EnsureNotArchived();
        Enabled = false;
        ArchivedAt = now;
    }

    private void EnsureNotArchived()
    {
        if (IsArchived) throw new BackupJobArchivedException();
    }

    public void Disable()
    {
        EnsureNotArchived();
        Enabled = false;
    }

    public void Enable(DateTimeOffset now)
    {
        EnsureNotArchived();
        if (!Enabled) Schedule = Schedule?.Reanchor(now);
        Enabled = true;
    }

    public void Reconfigure(BackupConfiguration configuration)
    {
        EnsureNotArchived();
        Configuration = configuration.ValidateForSave() with { };
    }

    public void Update(string name, AgentId agentId, BackupConfiguration configuration, BackupRetryPolicy retryPolicy, BackupOverlapPolicy overlapPolicy)
    {
        EnsureNotArchived();
        BackupGuard.Text(name, 200);
        ArgumentNullException.ThrowIfNull(agentId);
        if (!Enum.IsDefined(overlapPolicy)) throw new ArgumentException("Unknown overlap policy.");
        var validatedConfiguration = configuration.ValidateForSave();
        var validatedRetry = retryPolicy.Validate();
        Name = name.Trim();
        AgentId = agentId;
        Configuration = validatedConfiguration with { };
        RetryPolicy = validatedRetry with { };
        OverlapPolicy = overlapPolicy;
    }

    public void ChangeSchedule(BackupSchedule? schedule, BackupOverlapPolicy? overlapPolicy = null)
    {
        EnsureNotArchived();
        if (overlapPolicy is { } overlap)
        {
            if (!Enum.IsDefined(overlap)) throw new ArgumentException("Unknown overlap policy.");
            OverlapPolicy = overlap;
        }
        Schedule = schedule;
    }

    public void ChangeRetention(BackupRetentionPolicy policy)
    {
        EnsureNotArchived();
        RetentionPolicy = policy.Validate() with { };
    }
}

public sealed class BackupJobArchivedException() : InvalidOperationException("The backup job is archived.");
