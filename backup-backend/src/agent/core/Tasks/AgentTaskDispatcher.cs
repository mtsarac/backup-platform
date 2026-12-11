using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.Contracts.Downloads;

namespace BackupPlatform.Agent.Core.Tasks;

public sealed class AgentTaskDispatcher(BackupTaskWorker backups, RestoreTaskWorker restores, DeleteReplicaTaskWorker deletions, DownloadTaskWorker downloads,
    RestoreCleanupWorker cleanups, CapacityProbeTaskWorker capacity, ReplicaRepairTaskWorker repairs, FileBrowseTaskWorker browses) : IAgentTaskSink
{
    public bool TryPublish(AgentTaskEnvelope task) => task.Type switch
    {
        "database-backup" => backups.TryPublish(task),
        RestoreTaskTypes.DatabaseRestore or RestoreTaskTypes.DatabaseRestorePrecheck or RestoreTaskTypes.DatabaseRestoreDiscovery or RestoreTaskTypes.DatabaseRestoreVerification => restores.TryPublish(task),
        RestoreTaskTypes.DatabaseRestoreCleanup => cleanups.TryPublish(task),
        "delete-replica" => deletions.TryPublish(task),
        ReplicaLifecycleProtocol.RepairTaskType => repairs.TryPublish(task),
        DownloadTaskTypes.BackupDownload => downloads.TryPublish(task),
        BackupPlatform.Contracts.Storage.CapacityProbeProtocol.TaskType => capacity.TryPublish(task),
        BackupPlatform.Contracts.Files.FileBrowseProtocol.TaskType => browses.TryPublish(task),
        _ => false
    };
}
