using BackupPlatform.Contracts.Agents;

namespace BackupPlatform.Agent.Core.Tasks;

public interface IAgentTaskSink
{
    bool TryPublish(AgentTaskEnvelope task);
}
