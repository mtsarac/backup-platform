using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Protocol;

namespace BackupPlatform.Agents;

public sealed class AgentSecurityOptions
{
    public TimeSpan DefaultEnrollmentTokenLifetime { get; init; } = TimeSpan.FromHours(24);
    public TimeSpan MinimumEnrollmentTokenLifetime { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan MaximumEnrollmentTokenLifetime { get; init; } = TimeSpan.FromDays(7);
    public TimeSpan PendingCredentialLifetime { get; init; } = TimeSpan.FromHours(24);
    public ProtocolNegotiationContract Protocol { get; init; } = AgentProtocol.Current;
}
