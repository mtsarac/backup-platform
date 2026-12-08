using System.Buffers;
using System.Text.Json;
using System.Security.Cryptography;
using BackupPlatform.Application.Agents;
using BackupPlatform.Contracts.Agents;

namespace BackupPlatform.Infrastructure.Agents;

/// <summary>Immutable release directories on the operator-configured shared volume; atomic rename publishes a complete release.</summary>
public sealed class FileAgentUpdateManifestStore(string directory) : IAgentUpdateManifestStore
{
    private string Root => Path.IsPathFullyQualified(directory) ? directory : throw new InvalidOperationException("AgentUpdates:PackagesDirectory must be absolute.");

    private string ReleasePath(string platform, string version)
    {
        if (platform is not ("linux-x64" or "linux-arm64" or "win-x64") || !Version.TryParse(version, out var parsed) || parsed.ToString() != version)
            throw new ArgumentException("Invalid release platform or version.");
        return Path.Combine(Root, platform, version);
    }

    private const int CopyBufferSize = 81_920;

    public async Task SaveManifestAsync(AgentUpdateManifest manifest, Stream package, CancellationToken cancellationToken = default)
    {
        var target = ReleasePath(manifest.Payload.Platform, manifest.Payload.Version);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var staging = target + ".partial-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            await using (var file = new FileStream(Path.Combine(staging, "package"), FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true))
            {
                var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
                try
                {
                    int read;
                    while ((read = await package.ReadAsync(buffer.AsMemory(0, CopyBufferSize), cancellationToken)) > 0)
                    {
                        total += read;
                        // Stop at the declared size: an oversized upload must not fill the disk.
                        if (total > manifest.Payload.PackageSize) throw new AgentUpdatePackageMismatchException("package_size_mismatch");
                        hash.AppendData(buffer, 0, read);
                        await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
            }
            if (total != manifest.Payload.PackageSize) throw new AgentUpdatePackageMismatchException("package_size_mismatch");
            if (!string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), manifest.Payload.PackageSha256, StringComparison.OrdinalIgnoreCase))
                throw new AgentUpdatePackageMismatchException("package_hash_mismatch");
            await File.WriteAllTextAsync(Path.Combine(staging, "manifest.json"), JsonSerializer.Serialize(manifest), cancellationToken);
            try { Directory.Move(staging, target); }
            catch (IOException) when (Directory.Exists(target))
            {
                // The uploaded bytes match the manifest's hash and the stored release was verified when it was published, so equal manifests mean the same release.
                var storedManifest = Path.Combine(target, "manifest.json");
                var existing = File.Exists(storedManifest) ? JsonSerializer.Deserialize<AgentUpdateManifest>(await File.ReadAllTextAsync(storedManifest, cancellationToken)) : null;
                if (existing != manifest) throw new AgentUpdateConflictException();
            }
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    public async Task<AgentUpdateManifest?> GetLatestManifestAsync(string platform, CancellationToken cancellationToken = default)
    {
        _ = ReleasePath(platform, "0.0");
        var path = Path.Combine(Root, platform);
        if (!Directory.Exists(path)) return null;
        foreach (var version in Directory.EnumerateDirectories(path).Select(Path.GetFileName)
                     .Where(name => Version.TryParse(name, out var parsed) && !AgentUpdatePolicy.IsRetiredSeries(parsed)).OrderByDescending(name => Version.Parse(name!)))
        {
            var manifestPath = Path.Combine(path, version!, "manifest.json");
            if (File.Exists(Path.Combine(path, version!, "retired"))) continue;
            if (!File.Exists(manifestPath)) continue;
            return JsonSerializer.Deserialize<AgentUpdateManifest>(await File.ReadAllTextAsync(manifestPath, cancellationToken))
                ?? throw new InvalidDataException("Invalid persisted agent update manifest.");
        }
        return null;
    }

    public async Task<bool> SetRetiredAsync(string platform, string version, bool retired, CancellationToken cancellationToken = default)
    {
        var release = ReleasePath(platform, version);
        if (!File.Exists(Path.Combine(release, "manifest.json"))) return false;
        var marker = Path.Combine(release, "retired");
        if (retired) await File.WriteAllTextAsync(marker, "", cancellationToken);
        else File.Delete(marker);
        return true;
    }

    public Stream? OpenPackage(string platform, string version)
    {
        if (File.Exists(Path.Combine(ReleasePath(platform, version), "retired"))) return null;
        var package = Path.Combine(ReleasePath(platform, version), "package");
        return File.Exists(package) ? new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read, 81_920, FileOptions.Asynchronous | FileOptions.SequentialScan) : null;
    }
}
