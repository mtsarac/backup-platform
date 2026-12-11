using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Discovery;

public enum DiscoveryScanState
{
    Idle = 0,
    Requested,
    Running
}

public sealed class DiscoveryAgentState : ITenantOwned
{
    public const int DefaultIntervalMinutes = 360;
    public const int MinimumIntervalMinutes = 15;
    public const int MaximumIntervalMinutes = 10_080;
    public static readonly TimeSpan RunningTimeout = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan MinimumManualInterval = TimeSpan.FromSeconds(5);
    public const double JitterFraction = 0.10;

    private DiscoveryAgentState() { TenantId = null!; AgentId = null!; SourcesJson = "[]"; }

    private DiscoveryAgentState(TenantId tenantId, AgentId agentId)
    {
        ArgumentNullException.ThrowIfNull(tenantId);
        ArgumentNullException.ThrowIfNull(agentId);
        TenantId = tenantId;
        AgentId = agentId;
        Enabled = true;
        ScanIntervalMinutes = DefaultIntervalMinutes;
        IncludeDocker = true;
        SourcesJson = "[]";
    }

    public static DiscoveryAgentState CreateInitial(TenantId tenantId, AgentId agentId, string initialReason, DateTimeOffset now)
    {
        var state = new DiscoveryAgentState(tenantId, agentId);
        state.ScanRequestedAt = now;
        state.ScanRequestReason = initialReason;
        return state;
    }

    public AgentId AgentId { get; private set; }
    public TenantId TenantId { get; private set; }
    public bool Enabled { get; private set; }
    public int ScanIntervalMinutes { get; private set; }
    public bool IncludeDocker { get; private set; }
    public DateTimeOffset? ScanRequestedAt { get; private set; }
    public string? ScanRequestReason { get; private set; }
    public string? RequestedInstanceKey { get; private set; }
    public Guid? ScanId { get; private set; }
    public string? ScanReason { get; private set; }
    public DateTimeOffset? ScanStartedAt { get; private set; }
    public DateTimeOffset? NextScanDueAt { get; private set; }
    public DateTimeOffset? LastScanAt { get; private set; }
    public DateTimeOffset? LastSuccessfulScanAt { get; private set; }
    public string? LastOutcome { get; private set; }
    public string? LastFailureCode { get; private set; }
    public string SourcesJson { get; private set; }

    public bool IsRunning(DateTimeOffset now) => ScanId is not null && ScanStartedAt is { } started && now - started < RunningTimeout;

    public DiscoveryScanState StateAt(DateTimeOffset now) =>
        IsRunning(now) ? DiscoveryScanState.Running : ScanRequestedAt is not null ? DiscoveryScanState.Requested : DiscoveryScanState.Idle;

    public string? DueReason(DateTimeOffset now, string periodicReason)
    {
        if (!Enabled || IsRunning(now)) return null;
        if (ScanRequestedAt is not null) return ScanRequestReason;
        return NextScanDueAt is { } due && due <= now ? periodicReason : null;
    }

    public bool CanRequestManual(DateTimeOffset now) => ManualRetryAfter(now) <= TimeSpan.Zero;

    public TimeSpan ManualRetryAfter(DateTimeOffset now)
    {
        var last = ScanRequestedAt is { } requested && ScanStartedAt is { } started ? (requested > started ? requested : started) : ScanRequestedAt ?? ScanStartedAt;
        return last is { } at ? MinimumManualInterval - (now - at) : TimeSpan.Zero;
    }

    public void RequestScan(string reason, string? instanceKey, DateTimeOffset now)
    {
        var pending = ScanRequestedAt is not null;
        ScanRequestedAt = now;
        ScanRequestReason = reason;
        RequestedInstanceKey = pending && RequestedInstanceKey != instanceKey ? null : instanceKey;
    }

    public bool TryClaim(DateTimeOffset now, Guid scanId, string periodicReason, out string reason)
    {
        reason = DueReason(now, periodicReason)!;
        if (reason is null) return false;
        ScanId = scanId;
        ScanReason = reason;
        ScanStartedAt = now;
        ScanRequestedAt = null;
        ScanRequestReason = null;
        NextScanDueAt = now + RunningTimeout;
        return true;
    }

    public string? TakeRequestedInstanceKey()
    {
        var key = RequestedInstanceKey;
        RequestedInstanceKey = null;
        return key;
    }

    public bool Complete(Guid scanId, DateTimeOffset now, string outcome, string? failureCode, string sourcesJson, double jitter = 0)
    {
        if (ScanId != scanId) return false;
        ScanId = null;
        ScanReason = null;
        LastScanAt = now;
        LastOutcome = outcome;
        LastFailureCode = failureCode;
        SourcesJson = sourcesJson;
        if (outcome != "Failed") LastSuccessfulScanAt = now;
        NextScanDueAt = now + (outcome == "Failed" ? TimeSpan.FromMinutes(MinimumIntervalMinutes) : Interval(jitter));
        return true;
    }

    public void ChangeSettings(bool enabled, int scanIntervalMinutes, bool includeDocker, DateTimeOffset now)
    {
        if (scanIntervalMinutes is < MinimumIntervalMinutes or > MaximumIntervalMinutes)
            throw new ArgumentOutOfRangeException(nameof(scanIntervalMinutes), "The scan interval is outside the supported range.");
        var enabling = enabled && !Enabled;
        Enabled = enabled;
        ScanIntervalMinutes = scanIntervalMinutes;
        IncludeDocker = includeDocker;
        if (!enabled)
        {
            ScanRequestedAt = null;
            ScanRequestReason = null;
            RequestedInstanceKey = null;
            NextScanDueAt = null;
        }
        else if (enabling)
        {
            RequestScan("manual", null, now);
            NextScanDueAt = now + Interval(0);
        }
        else
        {
            NextScanDueAt = (ScanStartedAt ?? now) + Interval(0);
        }
    }

    private TimeSpan Interval(double jitter) =>
        TimeSpan.FromMinutes(ScanIntervalMinutes * (1 + Math.Clamp(jitter, -1, 1) * JitterFraction));
}
