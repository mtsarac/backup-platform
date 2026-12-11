using System.Text;

namespace BackupPlatform.Contracts.Agents;

public sealed record AgentEnrollmentRequest
{
    public string EnrollmentToken { get; init; } = string.Empty;
    public Guid InstallationId { get; init; }
    public string AgentVersion { get; init; } = string.Empty;
    public string ProtocolVersion { get; init; } = string.Empty;
    public string Platform { get; init; } = string.Empty;
    public string HostName { get; init; } = string.Empty;
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"InstallationId = {InstallationId}, AgentVersion = {AgentVersion}, ProtocolVersion = {ProtocolVersion}, Platform = {Platform}, EnrollmentToken = [redacted]");
        return true;
    }
}

public sealed record IssuedAgentCredential
{
    public Guid CredentialId { get; init; }
    public string Secret { get; init; } = string.Empty;
    public int Generation { get; init; }
    public DateTimeOffset IssuedAt { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"CredentialId = {CredentialId}, Generation = {Generation}, Secret = [redacted]");
        return true;
    }
}

public sealed record AgentServerProtocol
{
    public string Current { get; init; } = string.Empty;
    public string MinimumSupported { get; init; } = string.Empty;
    public string MaximumSupported { get; init; } = string.Empty;
}

public sealed record AgentEnrollmentResponse
{
    public Guid AgentId { get; init; }
    public IssuedAgentCredential Credential { get; init; } = new();
    public AgentServerProtocol Protocol { get; init; } = new();
}

public sealed record AgentIdentityResponse
{
    public Guid AgentId { get; init; }
    public Guid TenantId { get; init; }
    public Guid CredentialId { get; init; }
    public int CredentialGeneration { get; init; }
}

public sealed record AgentRotationConfirmationResponse
{
    public int CredentialGeneration { get; init; }
    public bool AlreadyConfirmed { get; init; }
}

public sealed record AgentApiError
{
    public string Error { get; init; } = string.Empty;
    public string? Message { get; init; }
    public AgentServerProtocol? SupportedProtocol { get; init; }
    public string? Action { get; init; }
    public int? RetryAfterSeconds { get; init; }
}
