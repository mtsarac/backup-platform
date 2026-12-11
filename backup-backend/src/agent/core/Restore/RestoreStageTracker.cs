using BackupPlatform.BackupProviders.Abstractions.Database;

namespace BackupPlatform.Agent.Core.Restore;

internal sealed class RestoreStageTracker
{
    private readonly object _gate = new();
    private readonly List<RestoreStageRecord> _records = [];
    private readonly IProgress<RestoreProgress>? _consumer;
    private readonly TimeProvider _time;
    private RestoreExecutionStage? _current;

    public RestoreStageTracker(IProgress<RestoreProgress>? consumer, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        _consumer = consumer;
        _time = time;
    }

    public RestoreExecutionStage? Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public IReadOnlyList<RestoreStageRecord> Records
    {
        get
        {
            lock (_gate)
            {
                return _records.ToArray();
            }
        }
    }

    public void Enter(RestoreExecutionStage stage)
    {
        if (!Enum.IsDefined(stage))
        {
            throw new ArgumentOutOfRangeException(nameof(stage), stage, "Unknown restore stage.");
        }

        lock (_gate)
        {
            if (_current == stage)
            {
                return;
            }

            if (IsTerminal(_current) || (_current is { } current && stage < current && !IsTerminal(stage)))
            {
                throw new InvalidOperationException($"A restore cannot move from {_current} to {stage}.");
            }

            var now = _time.GetUtcNow();
            if (_records.Count > 0)
            {
                _records[^1] = _records[^1] with { FinishedAt = now };
            }

            _records.Add(new RestoreStageRecord(stage, now, IsTerminal(stage) ? now : null));
            _current = stage;
            Publish(new RestoreProgress(stage, stage == RestoreExecutionStage.Completed ? 100 : null, null, null, now));
        }
    }

    public void Report(RestoreExecutionStage stage, double? percent, long? bytes, long? totalBytes)
    {
        lock (_gate)
        {
            if (IsTerminal(_current) || _current != stage)
            {
                return;
            }

            Publish(new RestoreProgress(
                stage,
                percent is { } value && !double.IsNaN(value) ? Math.Clamp(value, 0, 100) : null,
                bytes is >= 0 ? bytes : null,
                totalBytes is >= 0 ? totalBytes : null,
                _time.GetUtcNow()));
        }
    }

    public void Forward(RestoreProgress progress)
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

    private static bool IsTerminal(RestoreExecutionStage? stage) =>
        stage is RestoreExecutionStage.Completed or RestoreExecutionStage.Failed or RestoreExecutionStage.Cancelled;

    private void Publish(RestoreProgress progress)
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
