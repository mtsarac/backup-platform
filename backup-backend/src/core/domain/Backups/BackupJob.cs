using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Backups;

public sealed class BackupJob : ITenantOwned
{
    private readonly List<BackupPlanEntry> _plan = [];

    private BackupJob() { TenantId = null!; AgentId = null!; Name = null!; Configuration = null!; RetryPolicy = null!; RetentionPolicy = null!; }
    public BackupJob(Guid id, TenantId tenantId, string name, AgentId agentId, BackupConfiguration configuration, DateTimeOffset createdAt,
        BackupRetryPolicy? retryPolicy = null, BackupOverlapPolicy overlapPolicy = BackupOverlapPolicy.Skip, IEnumerable<BackupPlanEntry>? plan = null,
        BackupRetentionPolicy? retentionPolicy = null)
    {
        BackupGuard.Id(id);
        ArgumentNullException.ThrowIfNull(tenantId);
        ArgumentNullException.ThrowIfNull(agentId);
        BackupGuard.Text(name, 200);
        if (!Enum.IsDefined(overlapPolicy)) throw new ArgumentException("Unknown overlap policy.");
        Id = id;
        TenantId = tenantId;
        AgentId = agentId;
        Name = name.Trim();
        Configuration = configuration.ValidateForSave() with { };
        RetryPolicy = (retryPolicy ?? BackupRetryPolicy.Default).Validate();
        RetentionPolicy = (retentionPolicy ?? BackupRetentionPolicy.Default).Validate();
        OverlapPolicy = overlapPolicy;
        _plan.AddRange(plan ?? [BackupPlan.DefaultFull(createdAt)]);
        BackupPlan.EnsureValid(_plan);
        BackupPlan.EnsureCopyOnlyCompatible(_plan, Configuration.CopyOnly);
        CreatedAt = createdAt;
        Enabled = true;
    }
    public Guid Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public AgentId AgentId { get; private set; }
    public string Name { get; private set; }
    public IReadOnlyList<BackupPlanEntry> Plan => _plan;
    public BackupPlanEntry FullEntry => _plan.Single(entry => entry.BackupType == BackupTypes.Full);
    public BackupPlanEntry? Entry(string backupType) => _plan.SingleOrDefault(entry => entry.BackupType == backupType);
    public bool IsChainEnabled => BackupPlan.IsChainPlan(_plan);
    public BackupConfiguration Configuration { get; private set; }
    public BackupRetryPolicy RetryPolicy { get; private set; }
    public BackupRetentionPolicy RetentionPolicy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public bool Enabled { get; private set; }
    public DateTimeOffset? ArchivedAt { get; private set; }
    public bool IsArchived => ArchivedAt is not null;
    public BackupOverlapPolicy OverlapPolicy { get; private set; }

    public bool IsScheduled => Enabled && Plan.Any(entry => entry.Schedule.Enabled);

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
        if (!Enabled) Reanchor(now);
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
        BackupPlan.EnsureCopyOnlyCompatible(_plan, Configuration.CopyOnly);
        RetryPolicy = validatedRetry with { };
        OverlapPolicy = overlapPolicy;
    }

    public void ChangePlan(IEnumerable<BackupPlanEntry> plan, BackupOverlapPolicy? overlapPolicy = null)
    {
        EnsureNotArchived();
        if (overlapPolicy is { } overlap)
        {
            if (!Enum.IsDefined(overlap)) throw new ArgumentException("Unknown overlap policy.");
            OverlapPolicy = overlap;
        }
        var next = plan.ToArray();
        BackupPlan.EnsureValid(next);
        BackupPlan.EnsureCopyOnlyCompatible(next, Configuration.CopyOnly);
        _plan.Clear();
        _plan.AddRange(next);
    }

    public void ChangeEntry(string backupType, BackupSchedule schedule)
    {
        EnsureNotArchived();
        var next = _plan.ToArray();
        var position = Array.FindIndex(next, entry => entry.BackupType == backupType);
        if (position < 0)
        {
            if (backupType != BackupTypes.Full) throw new InvalidBackupScheduleException("plan", "entry_missing", "The plan has no entry of that type.");
            next = [.. next, BackupPlanEntry.Create(backupType, schedule)];
        }
        else next[position] = next[position].Change(schedule);
        BackupPlan.EnsureValid(next);
        BackupPlan.EnsureCopyOnlyCompatible(next, Configuration.CopyOnly);
        _plan.Clear();
        _plan.AddRange(next);
    }

    public void RemoveEntry(string backupType)
    {
        EnsureNotArchived();
        if (backupType == BackupTypes.Full) throw new InvalidBackupScheduleException("plan", "full_entry_required", "The full entry cannot be removed.");
        _plan.RemoveAll(entry => entry.BackupType == backupType);
    }

    private void Reanchor(DateTimeOffset now)
    {
        for (var index = 0; index < _plan.Count; index++) _plan[index] = _plan[index].Change(_plan[index].Schedule.Reanchor(now));
    }

    public void ChangeRetention(BackupRetentionPolicy policy)
    {
        EnsureNotArchived();
        RetentionPolicy = policy.Validate() with { };
    }
}

public sealed class BackupJobArchivedException() : InvalidOperationException("The backup job is archived.");
