using System.Diagnostics.Metrics;
using BackupPlatform.Domain.Backups;

namespace BackupPlatform.Application.Observability;

public sealed record HeartbeatAgeSnapshot(long WithinMinute, long WithinFiveMinutes, long WithinFifteenMinutes, long WithinHour, long OverHour, double MaxSeconds)
{
    public static readonly HeartbeatAgeSnapshot Empty = new(0, 0, 0, 0, 0, 0);
}

public sealed class PlatformMetrics : IDisposable
{
    public const string MeterName = "BackupPlatform";
    public const string MeterVersion = "1.0";

    private readonly Meter _meter = new(MeterName, MeterVersion);
    private readonly Counter<long> _backupRuns;
    private readonly Counter<long> _refusedCentralUploads;
    private ObservableGauge<long>? _heartbeatBuckets;
    private ObservableGauge<double>? _heartbeatMaximum;
    private Func<HeartbeatAgeSnapshot>? _heartbeatSnapshot;

    public PlatformMetrics()
    {
        _backupRuns = _meter.CreateCounter<long>("backup.runs", "{run}", "Terminal backup runs by outcome.");
        _refusedCentralUploads = _meter.CreateCounter<long>("central.upload.refusals", "{upload}", "Central uploads refused by reason.");
    }

    public void RecordBackupRun(BackupStatus status) =>
        _backupRuns.Add(1, new KeyValuePair<string, object?>("outcome", BackupOutcome(status)));

    public void RecordCentralUploadRefusal(string reason) =>
        _refusedCentralUploads.Add(1, new KeyValuePair<string, object?>("reason", reason));

    public void ObserveHeartbeatAge(Func<HeartbeatAgeSnapshot> snapshot)
    {
        _heartbeatSnapshot = snapshot;
        _heartbeatBuckets = _meter.CreateObservableGauge("agent.heartbeat.age", ObserveHeartbeatBuckets, unit: "s",
            description: "Agents whose last heartbeat is at most the bucket age, aggregated.");
        _heartbeatMaximum = _meter.CreateObservableGauge("agent.heartbeat.age.max", () => _heartbeatSnapshot().MaxSeconds, unit: "s",
            description: "The oldest last heartbeat age across agents.");
    }

    private IEnumerable<Measurement<long>> ObserveHeartbeatBuckets()
    {
        var snapshot = _heartbeatSnapshot?.Invoke() ?? HeartbeatAgeSnapshot.Empty;
        yield return new(snapshot.WithinMinute, new KeyValuePair<string, object?>("le", "60"));
        yield return new(snapshot.WithinFiveMinutes, new KeyValuePair<string, object?>("le", "300"));
        yield return new(snapshot.WithinFifteenMinutes, new KeyValuePair<string, object?>("le", "900"));
        yield return new(snapshot.WithinHour, new KeyValuePair<string, object?>("le", "3600"));
        yield return new(snapshot.OverHour, new KeyValuePair<string, object?>("le", "+Inf"));
    }

    public static string BackupOutcome(BackupStatus status) => status switch
    {
        BackupStatus.Succeeded => "succeeded",
        BackupStatus.Failed => "failed",
        BackupStatus.Cancelled => "cancelled",
        BackupStatus.AgentLost => "agent_lost",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Only a terminal backup run has an outcome metric.")
    };

    public void Dispose() => _meter.Dispose();
}
