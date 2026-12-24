namespace BackupPlatform.Application.Restores;

public sealed record RestoreTargetRequest(string Host, int? Port = null, bool IntegratedSecurity = false, string? DatabaseCredentialReference = null,
    bool Encrypt = true, bool TrustServerCertificate = false);

public sealed record RestoreOptionsRequest(bool? TerminateActiveConnections = null, bool? VerifyChecksum = null, bool? VerifyBackup = null)
{
    public BackupPlatform.Contracts.Restores.RestoreFileSelection? Files { get; init; }
}

public interface IRestoreRequestPayload
{
    System.Text.Json.JsonElement ShareId { get; }
}

public sealed record StartRestoreRequest(Guid AgentId, RestoreTargetRequest Target, string DatabaseName, Guid? ReplicaId = null, string? Mode = null,
    string? ConfirmOverwrite = null, RestoreOptionsRequest? Options = null, Guid? PrecheckId = null) : IRestoreRequestPayload
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public System.Text.Json.JsonElement ShareId { get; init; }
}

public sealed record StartChainRestoreRequest(Guid PrecheckId, Guid AgentId, RestoreTargetRequest Target, string DatabaseName, string? Mode = null,
    string? ConfirmOverwrite = null, RestoreOptionsRequest? Options = null) : IRestoreRequestPayload
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public System.Text.Json.JsonElement ShareId { get; init; }
}

public sealed record StartRestorePrecheckRequest(Guid AgentId, RestoreTargetRequest Target, string DatabaseName, Guid? ReplicaId = null, string? Mode = null,
    RestoreOptionsRequest? Options = null) : IRestoreRequestPayload
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public System.Text.Json.JsonElement ShareId { get; init; }
}

public sealed record StartRestoreVerificationRequest(Guid AgentId, RestoreTargetRequest Target, Guid? ReplicaId = null, RestoreOptionsRequest? Options = null) : IRestoreRequestPayload
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public System.Text.Json.JsonElement ShareId { get; init; }
}

public sealed record RestoreCleanupRequest(string? ConfirmDatabaseName = null) : IRestoreRequestPayload
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public System.Text.Json.JsonElement ShareId { get; init; }
}

public sealed record StartRestoreDiscoveryRequest(Guid AgentId, RestoreTargetRequest Target, Guid? ReplicaId = null) : IRestoreRequestPayload
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public System.Text.Json.JsonElement ShareId { get; init; }
}

public sealed class InvalidRestoreRequestException(string field, string code = "invalid_value") : ArgumentException("The restore request field is invalid.")
{
    public string Field { get; } = field;
    public string Code { get; } = code;
}
