using System.Diagnostics.Metrics;
using BackupPlatform.Application.Observability;
using BackupPlatform.Domain.Backups;

namespace BackupPlatform.UnitTests.Observability;

public sealed class PlatformMetricsTests
{
    private sealed record Measurement(string Name, long Value, IReadOnlyDictionary<string, object?> Tags);

    private static (List<Measurement> Measurements, MeterListener Listener) Listen()
    {
        var measurements = new List<Measurement>();
        var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, subscriber) =>
        {
            if (instrument.Meter.Name == PlatformMetrics.MeterName) subscriber.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            measurements.Add(new Measurement(instrument.Name, value, tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value))));
        listener.Start();
        return (measurements, listener);
    }

    [Fact]
    public void Backup_runs_are_counted_by_terminal_outcome()
    {
        var (measurements, listener) = Listen();
        using (listener)
        using (var metrics = new PlatformMetrics())
        {
            metrics.RecordBackupRun(BackupStatus.Succeeded);
            metrics.RecordBackupRun(BackupStatus.Failed);
            metrics.RecordBackupRun(BackupStatus.Failed);
            var runs = measurements.Where(measurement => measurement.Name == "backup.runs").ToList();
            Assert.Equal(3, runs.Count);
            Assert.All(runs, run => Assert.Equal(1, run.Value));
            Assert.Equal(2, runs.Count(run => Equals(run.Tags["outcome"], "failed")));
            Assert.Equal(1, runs.Count(run => Equals(run.Tags["outcome"], "succeeded")));
        }
    }

    [Fact]
    public void Central_upload_refusals_are_counted_by_reason()
    {
        var (measurements, listener) = Listen();
        using (listener)
        using (var metrics = new PlatformMetrics())
        {
            metrics.RecordCentralUploadRefusal("quota_exceeded");
            metrics.RecordCentralUploadRefusal("insufficient_space");
            var refusals = measurements.Where(measurement => measurement.Name == "central.upload.refusals").ToList();
            Assert.Equal(2, refusals.Count);
            Assert.Contains(refusals, refusal => Equals(refusal.Tags["reason"], "quota_exceeded"));
            Assert.Contains(refusals, refusal => Equals(refusal.Tags["reason"], "insufficient_space"));
        }
    }

    [Theory]
    [InlineData(BackupStatus.Pending)]
    [InlineData(BackupStatus.Running)]
    [InlineData(BackupStatus.RetryPending)]
    [InlineData(BackupStatus.Paused)]
    public void A_run_without_a_terminal_outcome_has_no_outcome_label(BackupStatus status) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => PlatformMetrics.BackupOutcome(status));

    [Theory]
    [InlineData(BackupStatus.Succeeded, "succeeded")]
    [InlineData(BackupStatus.Failed, "failed")]
    [InlineData(BackupStatus.Cancelled, "cancelled")]
    [InlineData(BackupStatus.AgentLost, "agent_lost")]
    public void Terminal_outcomes_are_bounded(BackupStatus status, string expected) =>
        Assert.Equal(expected, PlatformMetrics.BackupOutcome(status));
}
