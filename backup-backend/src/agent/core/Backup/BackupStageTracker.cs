using BackupPlatform.BackupProviders.Abstractions.Database;

namespace BackupPlatform.Agent.Core.Backup;

internal sealed class BackupStageTracker
{
    private readonly object _gate = new();
    private readonly List<BackupStageRecord> _records = [];
    private readonly IProgress<BackupProgress>? _consumer;
    private readonly TimeProvider _time;
    private BackupExecutionStage? _current;

    public BackupStageTracker(IProgress<BackupProgress>? consumer, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        _consumer = consumer;
        _time = time;
    }

    public BackupExecutionStage? Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public IReadOnlyList<BackupStageRecord> Records
    {
        get
        {
            lock (_gate)
            {
                return _records.ToArray();
            }
        }
    }

    public void Enter(BackupExecutionStage stage)
    {
        if (!Enum.IsDefined(stage))
        {
            throw new ArgumentOutOfRangeException(nameof(stage), stage, "Unknown backup stage.");
        }

        lock (_gate)
        {
            if (_current == stage)
            {
                return;
            }

            var nextDestination = stage == BackupExecutionStage.Uploading && _current == BackupExecutionStage.VerifyingReplica;
            if (IsTerminal(_current) || (_current is { } current && stage < current && !IsTerminal(stage) && !nextDestination))
            {
                throw new InvalidOperationException($"A backup cannot move from {_current} to {stage}.");
            }

            var now = _time.GetUtcNow();
            if (_records.Count > 0)
            {
                _records[^1] = _records[^1] with { FinishedAt = now };
            }

            _records.Add(new BackupStageRecord(stage, now, IsTerminal(stage) ? now : null));
            _current = stage;
            Publish(new BackupProgress(stage, stage == BackupExecutionStage.Completed ? 100 : null, null, null, now));
        }
    }

    public void Report(BackupExecutionStage stage, double? percent, long? bytes, long? totalBytes)
    {
        lock (_gate)
        {
            if (IsTerminal(_current) || _current != stage)
            {
                return;
            }

            Publish(new BackupProgress(
                stage,
                percent is { } value && !double.IsNaN(value) ? Math.Clamp(value, 0, 100) : null,
                bytes is >= 0 ? bytes : null,
                totalBytes is >= 0 ? totalBytes : null,
                _time.GetUtcNow()));
        }
    }

    public void Forward(BackupProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        if (IsTerminal(progress.Stage))
        {
            return;
        }

        lock (_gate)
        {
            if (IsTerminal(_current) || (_current is { } current && progress.Stage < current))
            {
                return;
            }

            Enter(progress.Stage);
            Report(progress.Stage, progress.Percent, progress.Bytes, progress.TotalBytes);
        }
    }

    private static bool IsTerminal(BackupExecutionStage? stage) =>
        stage is BackupExecutionStage.Completed or BackupExecutionStage.Failed or BackupExecutionStage.Cancelled;

    private void Publish(BackupProgress progress)
    {
        if (_consumer is null)
        {
            return;
        }

        try
        {
            _consumer.Report(progress);
        }
        catch (Exception)
        {
        }
    }
}
