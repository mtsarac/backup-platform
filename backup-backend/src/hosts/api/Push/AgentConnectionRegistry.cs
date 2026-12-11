using BackupPlatform.Domain.Identity;
using Microsoft.AspNetCore.SignalR;

namespace BackupPlatform.Api.Push;

public sealed class AgentConnectionRegistry
{
    private readonly Lock _gate = new();
    private readonly Dictionary<AgentId, Entry> _connections = [];

    public IReadOnlyCollection<AgentId> ConnectedAgents
    {
        get
        {
            lock (_gate)
            {
                return [.. _connections.Keys];
            }
        }
    }

    public void Register(AgentId agentId, HubCallerContext connection)
    {
        Entry? replaced;
        lock (_gate)
        {
            _connections.TryGetValue(agentId, out replaced);
            _connections[agentId] = new Entry(connection.ConnectionId, connection);
        }
        replaced?.Connection.Abort();
    }

    public void Unregister(AgentId agentId, string connectionId)
    {
        lock (_gate)
        {
            if (_connections.TryGetValue(agentId, out var entry) && entry.ConnectionId == connectionId)
            {
                _connections.Remove(agentId);
            }
        }
    }

    public string? FindConnectionId(AgentId agentId)
    {
        lock (_gate)
        {
            return _connections.TryGetValue(agentId, out var entry) ? entry.ConnectionId : null;
        }
    }

    public bool Abort(AgentId agentId)
    {
        Entry? entry;
        lock (_gate)
        {
            _connections.TryGetValue(agentId, out entry);
        }
        entry?.Connection.Abort();
        return entry is not null;
    }

    private sealed record Entry(string ConnectionId, HubCallerContext Connection);
}
