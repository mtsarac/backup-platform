using BackupPlatform.Contracts.Protocol;

namespace BackupPlatform.Contracts.Agents;

public static class AgentProtocol
{
    public static ProtocolVersion Current { get; } = new(1, 0);
}
