using BackupPlatform.Contracts.Protocol;

namespace BackupPlatform.Contracts.Agents;

public static class AgentProtocol
{
    public static ProtocolNegotiationContract Current { get; } = new(
        new ProtocolVersion(1, 0),
        new ProtocolVersionRange(new ProtocolVersion(1, 0), new ProtocolVersion(1, 0)));
}
