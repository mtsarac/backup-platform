using BackupPlatform.Agent.Core.Discovery;
using BackupPlatform.Agent.Core.Identity;

namespace BackupPlatform.Agent.Core.Connectivity;

public sealed partial class AgentConnectivityService
{
    private void StartDiscoveryScan(AgentLocalIdentity identity, CancellationToken cancellationToken)
    {
        if (_discovery is null || Interlocked.CompareExchange(ref _discoveryScanRunning, 1, 0) != 0)
        {
            return;
        }
        _discoveryScan = Task.Run(() => RunDiscoveryScanAsync(_discovery, identity, cancellationToken), CancellationToken.None);
    }

    private async Task RunDiscoveryScanAsync(IDiscoveryScanRunner discovery, AgentLocalIdentity identity, CancellationToken cancellationToken)
    {
        try
        {
            await discovery.RunAsync(identity, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            LogUnexpected("discovery scan", exception.GetType().Name);
        }
        finally
        {
            Volatile.Write(ref _discoveryScanRunning, 0);
        }
    }
}
