using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using BackupPlatform.Agents.Enrollment;

namespace BackupPlatform.Api.Endpoints;

public sealed record AgentDistributionStatusResponse(string? ServerUrl, IReadOnlyDictionary<string, bool> Packages);

public static class AgentDistributionEndpoints
{
    // The Windows setup wizard is one pipeline-built file for every deployment. The server address is stamped after the executable
    // as this trailer when it is downloaded, and the wizard reads it back from its own file (deploy/windows/installer/BackupAgentSetup.iss).
    // shortcut: an Authenticode signature would be invalidated by appended bytes; revisit when signing is added.
    public const string SetupTrailerPrefix = "\nBackupPlatformServer=";

    public static IEndpointRouteBuilder MapAgentDistributionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var dist = endpoints.MapGroup("/api/agent-dist").AllowAnonymous();
        dist.MapMethods("/install.ps1", ["GET", "HEAD"], () => Installer("install.ps1"));
        dist.MapMethods("/install-agent.sh", ["GET", "HEAD"], () => Installer("install-agent.sh"));
        dist.MapMethods("/SHA256SUMS.txt", ["GET", "HEAD"], GetChecksums);
        dist.MapMethods("/packages/{platform}", ["GET", "HEAD"], GetPackage);
        dist.MapGet("/status", async (IConfiguration configuration, PlatformAgentSettingsService settings, CancellationToken cancellationToken) => Results.Ok(new AgentDistributionStatusResponse(
            await settings.GetServerUrlAsync(cancellationToken) ?? PublicBaseUrl(configuration),
            new Dictionary<string, bool>
            {
                ["win-x64"] = PackagePath("win-x64", configuration) is not null,
                ["linux-x64"] = PackagePath("linux-x64", configuration) is not null,
                ["linux-arm64"] = PackagePath("linux-arm64", configuration) is not null,
                ["win-x64-setup"] = PackagePath("win-x64-setup", configuration) is not null
            })))
            .Produces<AgentDistributionStatusResponse>();
        return endpoints;
    }

    private static string ReadInstaller(string name)
    {
        using var stream = typeof(AgentDistributionEndpoints).Assembly.GetManifestResourceStream($"BackupPlatform.AgentInstallers.{name}")
            ?? throw new InvalidOperationException($"Embedded agent installer '{name}' is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static IResult Installer(string name) => Results.Content(ReadInstaller(name), "text/plain; charset=utf-8");

    // sha256sum format over the exact bytes each route serves, so `sha256sum -c` and Get-FileHash agree with the download.
    // These hashes come from the same origin as the files: they detect corruption and stale caches, not a compromised server.
    private static async Task<IResult> GetChecksums(IConfiguration configuration, PlatformAgentSettingsService settings, HttpContext context, CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        foreach (var name in new[] { "install.ps1", "install-agent.sh" })
            lines.Add($"{Convert.ToHexStringLower(SHA256.HashData(new UTF8Encoding(false).GetBytes(ReadInstaller(name))))}  {name}");
        foreach (var platform in new[] { "win-x64", "linux-x64", "linux-arm64" })
            if (PackagePath(platform, configuration) is { } path)
                lines.Add($"{await FileHashAsync(path, cancellationToken)}  {Path.GetFileName(path)}");
        var serverUrl = await settings.GetServerUrlAsync(cancellationToken) ?? PublicBaseUrl(configuration);
        if (serverUrl is not null && PackagePath("win-x64-setup", configuration) is { } setupPath)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var file = File.OpenRead(setupPath))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await file.ReadAsync(buffer, cancellationToken)) > 0) hash.AppendData(buffer.AsSpan(0, read));
            }
            hash.AppendData(Encoding.UTF8.GetBytes($"{SetupTrailerPrefix}{serverUrl}\n"));
            lines.Add($"{Convert.ToHexStringLower(hash.GetHashAndReset())}  {Path.GetFileName(setupPath)}");
        }
        context.Response.Headers.CacheControl = "no-store";
        return Results.Text(string.Concat(lines.Select(line => line + "\n")), "text/plain; charset=utf-8");
    }

    private static readonly ConcurrentDictionary<string, (long Length, DateTime Modified, string Hash)> FileHashes = new();

    private static async Task<string> FileHashAsync(string path, CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        if (FileHashes.TryGetValue(path, out var cached) && cached.Length == info.Length && cached.Modified == info.LastWriteTimeUtc) return cached.Hash;
        await using var stream = File.OpenRead(path);
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
        FileHashes[path] = (info.Length, info.LastWriteTimeUtc, hash);
        return hash;
    }

    private static async Task<IResult> GetPackage(string platform, IConfiguration configuration, PlatformAgentSettingsService settings, CancellationToken cancellationToken)
    {
        if (platform is not ("win-x64" or "linux-x64" or "linux-arm64" or "win-x64-setup"))
            return Results.BadRequest(new { error = "invalid_platform" });
        var path = PackagePath(platform, configuration);
        if (path is null) return Results.NotFound(new { error = "package_not_found" });
        if (platform != "win-x64-setup")
            return Results.File(path, platform == "win-x64" ? "application/zip" : "application/gzip", Path.GetFileName(path));
        var serverUrl = await settings.GetServerUrlAsync(cancellationToken) ?? PublicBaseUrl(configuration);
        if (serverUrl is null) return Results.Conflict(new { error = "server_url_not_configured" });
        var setup = await File.ReadAllBytesAsync(path, cancellationToken);
        var trailer = System.Text.Encoding.UTF8.GetBytes($"{SetupTrailerPrefix}{serverUrl}\n");
        return Results.File([.. setup, .. trailer], "application/vnd.microsoft.portable-executable", Path.GetFileName(path));
    }

    private static string? PackagePath(string platform, IConfiguration configuration)
    {
        var directory = configuration["AgentDistribution:PackagesDirectory"];
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory)) return null;
        var fileName = platform switch { "win-x64" => "backup-agent-win-x64.zip", "win-x64-setup" => "backup-agent-win-x64-setup.exe", _ => $"backup-agent-{platform}.tar.gz" };
        var path = Path.Combine(directory, fileName);
        return File.Exists(path) && new FileInfo(path).Length > 0 ? path : null;
    }

    private static string? PublicBaseUrl(IConfiguration configuration) =>
        AgentServerUrl.TryNormalize(configuration["AgentDistribution:PublicBaseUrl"], out var normalized) ? normalized : null;
}
