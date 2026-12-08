using BackupPlatform.Api.Security;
using BackupPlatform.Application.Agents;
using BackupPlatform.Contracts.Agents;
using Microsoft.AspNetCore.Builder;
using BackupPlatform.Encryption;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BackupPlatform.Api.Endpoints;

public static class AgentUpdateEndpoints
{
    public static IEndpointRouteBuilder MapAgentUpdateEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Platform Admin can publish updates
        var platform = endpoints.MapGroup("/api/platform/agent-updates")
            .RequireAuthorization(AuthorizationPolicies.PlatformAdmin);

        platform.MapPost("", PublishUpdateAsync).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(360L * 1024 * 1024));
        platform.MapPut("/{platform}/{version}/retirement", RetireUpdateAsync);
        platform.MapDelete("/{platform}/{version}/retirement", RestoreUpdateAsync);

        // Agents can check for manifest and download package
        var agent = endpoints.MapGroup("/api/agent/updates")
            .WithMetadata(new AgentApiEndpoint(), new RequiresAgentProtocol())
            .RequireAuthorization(AuthorizationPolicies.Agent);

        agent.MapGet("/manifest", GetLatestManifestAsync);
        agent.MapGet("/packages/{platform}/{version}", DownloadPackage);

        return endpoints;
    }

    /// <summary>Header carrying the signed manifest, base64 of its JSON; the request body is the raw package, streamed to disk without being held in memory.</summary>
    public const string ManifestHeader = "X-Agent-Update-Manifest";

    private static async Task<IResult> PublishUpdateAsync(
        HttpRequest request,
        IAgentUpdateManifestStore store,
        IConfiguration configuration,
        BackupPlatform.Application.Identity.ICurrentUser user,
        BackupPlatform.Agents.Enrollment.IPlatformAgentSettingsStore audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        AgentUpdateManifest? manifest;
        try
        {
            var header = request.Headers[ManifestHeader].ToString();
            manifest = header.Length is > 0 and <= 32_768
                ? System.Text.Json.JsonSerializer.Deserialize<AgentUpdateManifest>(Convert.FromBase64String(header), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))
                : null;
        }
        catch (Exception exception) when (exception is FormatException or System.Text.Json.JsonException) { manifest = null; }
        if (manifest?.Payload is not { PackageSize: > 0 and <= 256L * 1024 * 1024 } payload
            || string.IsNullOrWhiteSpace(manifest.KeyId)
            || !Version.TryParse(payload.Version, out var version) || version.ToString() != payload.Version
            || !Version.TryParse(payload.MinimumSupportedVersion, out var minimum) || minimum > version || AgentUpdatePolicy.IsRetiredSeries(version)
            || payload.DownloadUrl?.EndsWith($"/api/agent/updates/packages/{payload.Platform}/{payload.Version}", StringComparison.Ordinal) != true
            || payload.Platform is not ("linux-x64" or "linux-arm64" or "win-x64")
            || (request.ContentLength is { } length && length != payload.PackageSize))
            return Results.BadRequest(new { error = "invalid_manifest" });
        var trustedPem = configuration.GetSection("AgentUpdates:TrustedKeys")[manifest.KeyId];
        if (string.IsNullOrWhiteSpace(trustedPem)) return Results.BadRequest(new { error = "untrusted_signing_key" });
        using var publicKey = System.Security.Cryptography.ECDsa.Create();
        try { publicKey.ImportFromPem(trustedPem); }
        catch (Exception exception) when (exception is ArgumentException or System.Security.Cryptography.CryptographicException) { return Results.Problem("The configured update verification key is invalid.", statusCode: 503); }
        if (!AgentUpdateManifestVerifier.Verify(manifest, publicKey.ExportSubjectPublicKeyInfo()))
            return Results.BadRequest(new { error = "invalid_manifest_signature" });

        try { await store.SaveManifestAsync(manifest, request.Body, cancellationToken); }
        catch (AgentUpdatePackageMismatchException mismatch) { return Results.BadRequest(new { error = mismatch.Code, message = "Uploaded package does not match the manifest payload." }); }
        catch (AgentUpdateConflictException) { return Results.Conflict(new { error = "release_already_published" }); }
        await audit.RecordUpdatePublishedAsync(user.UserId!, payload.Platform, payload.Version, payload.PackageSha256, payload.PackageSize, manifest.KeyId, time.GetUtcNow(), cancellationToken);
        return Results.Created($"/api/agent/updates/packages/{payload.Platform}/{payload.Version}", manifest);
    }

    private static Task<IResult> RetireUpdateAsync(string platform, string version, IAgentUpdateManifestStore store,
        BackupPlatform.Application.Identity.ICurrentUser user, BackupPlatform.Agents.Enrollment.IPlatformAgentSettingsStore audit,
        TimeProvider time, CancellationToken cancellationToken) => SetRetirementAsync(platform, version, true, store, user, audit, time, cancellationToken);

    private static Task<IResult> RestoreUpdateAsync(string platform, string version, IAgentUpdateManifestStore store,
        BackupPlatform.Application.Identity.ICurrentUser user, BackupPlatform.Agents.Enrollment.IPlatformAgentSettingsStore audit,
        TimeProvider time, CancellationToken cancellationToken) => SetRetirementAsync(platform, version, false, store, user, audit, time, cancellationToken);

    private static async Task<IResult> SetRetirementAsync(string platform, string version, bool retired, IAgentUpdateManifestStore store,
        BackupPlatform.Application.Identity.ICurrentUser user, BackupPlatform.Agents.Enrollment.IPlatformAgentSettingsStore audit,
        TimeProvider time, CancellationToken cancellationToken)
    {
        if (platform is not ("linux-x64" or "linux-arm64" or "win-x64")
            || !Version.TryParse(version, out var parsed) || parsed.ToString() != version)
            return Results.BadRequest(new { error = "invalid_release" });
        if (!await store.SetRetiredAsync(platform, version, retired, cancellationToken))
            return Results.NotFound(new { error = "release_not_found" });
        await audit.RecordUpdateRetirementAsync(user.UserId!, platform, version, retired, time.GetUtcNow(), cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> GetLatestManifestAsync(
        string platform,
        IAgentUpdateManifestStore store,
        CancellationToken cancellationToken)
    {
        if (platform is not ("linux-x64" or "linux-arm64" or "win-x64"))
        {
            return Results.BadRequest(new { error = "platform_required" });
        }

        var manifest = await store.GetLatestManifestAsync(platform, cancellationToken);
        if (manifest is null)
        {
            return Results.NotFound(new { error = "no_update_available" });
        }

        return Results.Ok(manifest);
    }

    private static IResult DownloadPackage(
        string platform,
        string version,
        IAgentUpdateManifestStore store)
    {
        if (platform is not ("linux-x64" or "linux-arm64" or "win-x64")
            || !Version.TryParse(version, out var parsed) || parsed.ToString() != version)
            return Results.BadRequest(new { error = "invalid_release" });
        var package = store.OpenPackage(platform, version);
        if (package is null)
        {
            return Results.NotFound(new { error = "package_not_found" });
        }

        return Results.File(package, "application/octet-stream", $"backup-agent-{platform}-{version}" + (platform == "win-x64" ? ".zip" : ".tar.gz"));
    }
}
