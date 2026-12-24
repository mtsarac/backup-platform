using System.Text.Json.Serialization;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.Domain.Restores;

namespace BackupPlatform.Application.Restores;

public sealed record RestoreTargetView(string Host, int? Port, bool IntegratedSecurity, string? DatabaseCredentialReference, bool Encrypt, bool TrustServerCertificate);

public sealed record RestoreOptionsView(bool TerminateActiveConnections, bool VerifyChecksum, bool VerifyBackup, RestoreFileSelection? Files = null);

public sealed record RestoreProgressView(string? Stage, double? Percent, DateTimeOffset? At);

public sealed record RestoreAttemptView(Guid Id, int Number, [property: JsonConverter(typeof(JsonStringEnumConverter<RestoreStatus>))] RestoreStatus Status, DateTimeOffset CreatedAt, DateTimeOffset? LeasedAt, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt,
    string? FailureCode, string? Reason, [property: JsonConverter(typeof(JsonStringEnumConverter<RestoreTargetState>))] RestoreTargetState? TargetState, string? ProgressStage, double? ProgressPercent, DateTimeOffset? ProgressAt);

public sealed record RestoreCleanupView([property: JsonConverter(typeof(JsonStringEnumConverter<RestoreCleanupKind>))] RestoreCleanupKind Kind, [property: JsonConverter(typeof(JsonStringEnumConverter<RestoreCleanupState>))] RestoreCleanupState State, string? DatabaseName, int Attempts, DateTimeOffset? NextAttemptAt, string? LastFailureCode, string? Reason,
    bool NeedsAttention, bool CanRequest, DateTimeOffset? RetainedUntil);

public sealed record RestorePartView(Guid Id, int Ordinal, Guid ArtifactId, Guid ReplicaId, string BackupType, decimal? FirstLsn, decimal? LastLsn,
    [property: JsonConverter(typeof(JsonStringEnumConverter<RestorePartOutcome>))] RestorePartOutcome Outcome, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt);

public sealed record RestoreView(Guid Id, Guid ArtifactId, Guid ReplicaId, Guid AgentId, [property: JsonConverter(typeof(JsonStringEnumConverter<RestoreStatus>))] RestoreStatus Status, [property: JsonConverter(typeof(JsonStringEnumConverter<RestoreMode>))] RestoreMode Mode, [property: JsonConverter(typeof(JsonStringEnumConverter<RestoreOverwritePolicy>))] RestoreOverwritePolicy OverwritePolicy, [property: JsonConverter(typeof(JsonStringEnumConverter<RestoreSourceAccess>))] RestoreSourceAccess SourceAccess, string DatabaseName,
    RestoreTargetView Target, RestoreOptionsView Options, DateTimeOffset CreatedAt, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt, DateTimeOffset? CancellationRequestedAt,
    string? FailureCode, string? Reason, [property: JsonConverter(typeof(JsonStringEnumConverter<RestoreTargetState>))] RestoreTargetState? TargetState, string? TargetStateSummary, RestoreProgressView Progress, bool ReplicaPinned, RestoreTaskResult? Result,
    IReadOnlyList<RestoreAttemptView> Attempts, [property: JsonConverter(typeof(JsonStringEnumConverter<RestorePurpose>))] RestorePurpose Purpose = RestorePurpose.Execution, Guid? PrecheckId = null, RestoreCleanupView? Cleanup = null, string? VerificationOutcome = null,
    DateTimeOffset? RequestedTargetTime = null, DateTimeOffset? EffectiveTargetTime = null, Guid? ChainId = null, IReadOnlyList<RestorePartView>? Parts = null);

public sealed record RestorePageView(IReadOnlyList<RestoreView> Items, long TotalCount, int Page, int PageSize);
