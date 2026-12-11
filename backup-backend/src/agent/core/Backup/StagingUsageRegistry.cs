namespace BackupPlatform.Agent.Core.Backup;

public sealed class StagingUsageRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<string, int> _holds = new(StringComparer.OrdinalIgnoreCase);

    public IDisposable Hold(string fileName)
    {
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        lock (_gate)
        {
            _holds[fileName] = _holds.GetValueOrDefault(fileName) + 1;
        }

        return new Lease(this, fileName);
    }

    public bool IsHeld(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        lock (_gate)
        {
            return _holds.ContainsKey(fileName);
        }
    }

    private void Release(string fileName)
    {
        lock (_gate)
        {
            if (!_holds.TryGetValue(fileName, out var count))
            {
                return;
            }

            if (count <= 1)
            {
                _holds.Remove(fileName);
            }
            else
            {
                _holds[fileName] = count - 1;
            }
        }
    }

    private sealed class Lease(StagingUsageRegistry owner, string fileName) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                owner.Release(fileName);
            }
        }
    }
}
