using System.Globalization;
using BackupPlatform.BackupProviders.Abstractions.Database;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.BackupProviders.MSSQL.Backup;

internal sealed partial class BackupProgressReporter(IProgress<BackupProgress>? progress, TimeProvider time, ILogger logger)
{
    public const int StatsMessageNumber = 3211;

    private readonly object _gate = new();
    private BackupExecutionStage? _stage;
    private double? _percent;

    public BackupExecutionStage CurrentStage
    {
        get
        {
            lock (_gate)
            {
                return _stage ?? BackupExecutionStage.Preparing;
            }
        }
    }

    public bool EnterStage(BackupExecutionStage stage)
    {
        if (stage is not (BackupExecutionStage.Preparing or BackupExecutionStage.BackingUp or BackupExecutionStage.Verifying))
        {
            throw new ArgumentOutOfRangeException(nameof(stage), stage, "A database provider reports only Preparing, BackingUp and Verifying.");
        }

        lock (_gate)
        {
            if (_stage is { } current && stage <= current)
            {
                return false;
            }

            _stage = stage;
            _percent = null;
            Report(new BackupProgress(stage, null, null, null, time.GetUtcNow()));
            return true;
        }
    }

    public void OnInfoMessage(SqlInfoMessageEventArgs args)
    {
        foreach (SqlError error in args.Errors)
        {
            if (error.Number == StatsMessageNumber && TryParsePercent(error.Message, out var percent))
            {
                ReportPercent(percent);
            }
        }
    }

    internal static bool TryParsePercent(string? message, out int percent)
    {
        percent = 0;
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        var text = message.AsSpan().TrimStart();
        var end = 0;
        while (end < text.Length && char.IsAsciiDigit(text[end]))
        {
            end++;
        }

        return end > 0
            && int.TryParse(text[..end], NumberStyles.None, CultureInfo.InvariantCulture, out percent)
            && percent is >= 0 and <= 100;
    }

    public void ReportPercent(double percent)
    {
        lock (_gate)
        {
            if (_stage != BackupExecutionStage.BackingUp || percent is < 0 or > 100 || percent < _percent)
            {
                return;
            }

            _percent = percent;
            Report(new BackupProgress(BackupExecutionStage.BackingUp, percent, null, null, time.GetUtcNow()));
        }
    }

    public void ReportBytes(long bytes)
    {
        lock (_gate)
        {
            if (_stage != BackupExecutionStage.BackingUp || bytes < 0)
            {
                return;
            }

            Report(new BackupProgress(BackupExecutionStage.BackingUp, _percent, bytes, null, time.GetUtcNow()));
        }
    }

    private void Report(BackupProgress value)
    {
        if (progress is null)
        {
            return;
        }

        try
        {
            progress.Report(value);
        }
        catch (Exception exception)
        {
            LogReportFailed(logger, exception, value.Stage);
        }
    }

    [LoggerMessage(EventId = 21, Level = LogLevel.Debug, Message = "Progress consumer threw and was ignored: Stage={Stage}")]
    private static partial void LogReportFailed(ILogger logger, Exception exception, BackupExecutionStage stage);
}
