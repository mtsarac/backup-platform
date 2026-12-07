using System.Text.Json.Serialization;

namespace BackupPlatform.Application.Backups;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackupRunViewStatus { Pending, Leased, Running, Paused, RetryPending, CancellationRequested, Succeeded, Failed, Cancelled, AgentLost }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackupTriggerView { Manual, Scheduled, Retry, ManualRetry, AutomaticRetry }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackupSizeAnomalyView { BaselinePending, Normal, SizeAnomalyWarning }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackupHealthState { Healthy, Degraded, Critical }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackupPauseReasonView { Operator, TimeRule, PausedByNetworkError }
