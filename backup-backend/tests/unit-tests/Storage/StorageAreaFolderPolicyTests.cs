using BackupPlatform.Api.Storage;
using BackupPlatform.Domain.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;

namespace BackupPlatform.UnitTests.Storage;

public sealed class StorageAreaFolderPolicyTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "bp-tests",
        "bp-folder-policy-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string NewDirectory(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static IConfiguration Config(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    [Fact]
    public void Every_configured_product_folder_key_is_in_the_shared_rule()
    {
        var repoRoot = FindRepoRoot();
        var files = new[]
        {
            Path.Combine(repoRoot, "docker-compose.yml"),
            Path.Combine(repoRoot, "deploy/docker-compose.prod.yml"),
            Path.Combine(repoRoot, "deploy/docker-compose.traefik.yml"),
            Path.Combine(repoRoot, "backup-backend/Dockerfile")
        };
        var configuredKeys = files.SelectMany(File.ReadLines)
            .SelectMany(line => line.Split([' ', ':', '=', '"', '\t'], StringSplitOptions.RemoveEmptyEntries))
            .Where(token => token.Contains("__"))
            .Select(token => token.Replace("__", ":"))
            .Where(key => key.EndsWith("Directory", StringComparison.Ordinal) || key.EndsWith("Path", StringComparison.Ordinal))
            .Where(key => key.StartsWith("Secrets:", StringComparison.Ordinal)
                || key.StartsWith("Encryption:", StringComparison.Ordinal)
                || key.StartsWith("AgentSecurity:", StringComparison.Ordinal)
                || key.StartsWith("GoogleDrive:", StringComparison.Ordinal)
                || key.StartsWith("AgentDistribution:", StringComparison.Ordinal)
                || key.StartsWith("AgentUpdates:", StringComparison.Ordinal)
                || key.StartsWith("Audit:", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(configuredKeys);
        var ruleKeys = StorageAreaFolderPolicy.ConfigurationKeys.Select(key => key.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var key in configuredKeys)
        {
            Assert.Contains(key, ruleKeys);
        }

        var mountInfo = Path.Combine(_root, "mountinfo");
        var storage = NewDirectory("storage");
        File.WriteAllLines(mountInfo,
        [
            "21 1 0:21 / / rw,relatime - overlay overlay rw",
            $"33 21 8:16 / {storage} rw,relatime - ext4 /dev/sdb1 rw"
        ]);
        var mounts = StorageAreaMountInfo.Parse(File.ReadAllLines(mountInfo));

        foreach (var key in configuredKeys)
        {
            var product = NewDirectory("product-" + key.Replace(':', '-'));
            var child = Path.Combine(product, "nested");
            Directory.CreateDirectory(child);
            var value = key.EndsWith("Path", StringComparison.Ordinal) ? Path.Combine(product, "cert.pfx") : product;
            var policy = new StorageAreaFolderPolicy(Config(new Dictionary<string, string?> { [key] = value, ["Storage:Areas:MountInfoPath"] = mountInfo }));
            Assert.False(policy.IsAllowed(product, mounts), key);
            Assert.False(policy.IsAllowed(child, mounts), key);
            Assert.False(policy.IsAllowed(_root, mounts), key);
            Assert.True(policy.IsAllowed(storage, mounts), key);
        }
    }

    [Fact]
    public void Refuses_parent_mount_bind_mount_symlink_and_relative_config_value()
    {
        var parentMount = NewDirectory("data");
        var keys = Path.Combine(parentMount, "keys");
        var storage = NewDirectory("storage");
        var bindTarget = NewDirectory("bind-target");
        var link = Path.Combine(storage, "keys-link");
        Directory.CreateDirectory(keys);
        Directory.CreateSymbolicLink(link, keys);
        var relativeDirectory = "relative-keys";
        var relativeKeys = Path.GetFullPath(relativeDirectory, AppContext.BaseDirectory);
        if (Directory.Exists(relativeKeys)) Directory.Delete(relativeKeys, recursive: true);
        Directory.CreateDirectory(relativeKeys);
        try
        {
            var mountInfo = Path.Combine(_root, "mountinfo");
            File.WriteAllLines(mountInfo,
            [
                "21 1 0:21 / / rw,relatime - overlay overlay rw",
                $"32 21 8:1 / {parentMount} rw,relatime - ext4 /dev/sda1 rw",
                $"33 21 8:16 / {storage} rw,relatime - ext4 /dev/sdb1 rw",
                $"34 21 8:1 /keys {bindTarget} rw,relatime - ext4 /dev/sda1 rw"
            ]);
            var mounts = StorageAreaMountInfo.Parse(File.ReadAllLines(mountInfo));
            var config = Config(new Dictionary<string, string?>
            {
                ["Secrets:DataProtection:KeysDirectory"] = relativeDirectory,
                ["AgentSecurity:Mtls:IssuerDirectory"] = keys
            });
            var policy = new StorageAreaFolderPolicy(config);

            Assert.False(policy.IsAllowed("/", mounts));
            Assert.False(policy.IsAllowed(parentMount, mounts));
            Assert.False(policy.IsAllowed(keys, mounts));
            Assert.False(policy.IsAllowed(link, mounts));
            Assert.False(policy.IsAllowed(bindTarget, mounts));
            Assert.False(policy.IsAllowed(relativeKeys, mounts));
            Assert.True(policy.IsAllowed(Path.Combine(storage, "subfolder"), mounts));
        }
        finally
        {
            if (Directory.Exists(relativeKeys)) Directory.Delete(relativeKeys, recursive: true);
        }
    }

    [Fact]
    public void Refuses_folders_that_do_not_lie_below_a_mount()
    {
        var config = Config(new Dictionary<string, string?>());
        var mounts = StorageAreaMountInfo.Parse(["33 21 8:16 / /mnt/storage rw,relatime - ext4 /dev/sdb1 rw"]);
        var policy = new StorageAreaFolderPolicy(config);
        Assert.False(policy.IsAllowed(_root, mounts));
        Assert.True(policy.IsAllowed("/mnt/storage", mounts));
        Assert.True(policy.IsAllowed("/mnt/storage/nested", mounts));
    }

    [Fact]
    public async Task Discovery_skips_write_probe_for_already_used_mounts()
    {
        var mountInfo = new[]
        {
            "33 21 8:16 / /mnt/used rw,relatime - ext4 /dev/sdb1 rw",
            "34 21 8:18 / /mnt/good rw,relatime - ext4 /dev/sdc1 rw"
        };
        var existing = new[]
        {
            new StorageAreaEntry(Guid.NewGuid(), "Used", "/mnt/used", "device:8:16", null, true, false, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
        };
        var probed = new List<string>();
        var result = await StorageAreaMountedFolderDiscovery.DiscoverFromLinesAsync(
            mountInfo,
            _ => true,
            existing,
            (path, _) =>
            {
                probed.Add(path);
                return new StorageAreaMountProbeResult(true, true, true, 1000, 500);
            },
            maxConcurrency: 4,
            time: TimeProvider.System);

        Assert.Equal(["/mnt/good"], probed);
        var used = Assert.Single(result, item => item.Path == "/mnt/used");
        Assert.Equal(StorageAreaMountedFolderReasons.AlreadyUsed, used.UnusableReason);
        Assert.True(Assert.Single(result, item => item.Path == "/mnt/good").Usable);
    }

    [Fact]
    public async Task Discovery_marks_a_mount_not_responding_when_its_probe_does_not_answer()
    {
        using var gate = new ManualResetEventSlim(false);
        var result = await StorageAreaMountedFolderDiscovery.DiscoverFromLinesAsync(
            ["34 21 8:17 / /mnt/dead rw,relatime - nfs server:/export rw"],
            _ => true,
            [],
            (_, _) =>
            {
                gate.Wait();
                return new StorageAreaMountProbeResult(true, true, true, 1000, 500);
            },
            probeTimeout: TimeSpan.FromMilliseconds(100),
            maxConcurrency: 1,
            time: TimeProvider.System);
        gate.Set();

        var dead = Assert.Single(result);
        Assert.False(dead.Usable);
        Assert.Equal(StorageAreaMountedFolderReasons.NotResponding, dead.UnusableReason);
        Assert.Null(dead.TotalBytes);
    }

    [Fact]
    public async Task Discovery_caches_the_answer_for_a_few_seconds()
    {
        var clock = new FakeTimeProvider();
        var configuration = Config(new Dictionary<string, string?>
        {
            ["Storage:Areas:MountInfoPath"] = Path.Combine(_root, "mountinfo")
        });
        File.WriteAllLines(Path.Combine(_root, "mountinfo"),
        [
            "21 1 0:21 / / rw,relatime - overlay overlay rw",
            $"33 21 8:16 / {_root} rw,relatime - ext4 /dev/sdb1 rw"
        ]);
        var calls = 0;
        var discovery = new StorageAreaMountedFolderDiscovery(configuration, new StaticStorageAreaCatalog([]), clock,
            (_, _) => { calls++; return new StorageAreaMountProbeResult(true, true, true, 1000, 500); });
        var first = await discovery.ListAsync(CancellationToken.None);
        var second = await discovery.ListAsync(CancellationToken.None);
        Assert.Equal(1, calls);
        Assert.Equal(first.Count, second.Count);
        clock.Advance(TimeSpan.FromSeconds(10));
        await discovery.ListAsync(CancellationToken.None);
        Assert.Equal(2, calls);
    }

    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "docker-compose.yml"))) return current.FullName;
            current = current.Parent;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }

    private sealed class StaticStorageAreaCatalog(IReadOnlyList<StorageAreaEntry> items) : IStorageAreaCatalog
    {
        public IReadOnlyList<StorageAreaEntry> Areas => items;
        public IReadOnlyDictionary<Guid, Guid> WorkspaceAreaIds => new Dictionary<Guid, Guid>();
        public Task EnsureLoadedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public bool TryGetAreaForWorkspace(Guid workspaceId, out StorageAreaEntry area) { area = null!; return false; }
        public bool IsAvailable(Guid areaId) => false;
        public int WorkspaceCount(Guid areaId) => 0;
    }
}
