namespace BackupPlatform.Agent.Core.Discovery;

public sealed record ListenerProbeResult(bool Connected, bool Recognized, string? Version);

public interface IListenerProbe
{
    Task<ListenerProbeResult> ProbeAsync(string engine, int port, CancellationToken cancellationToken);
}
