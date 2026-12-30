using System.Text.Json.Serialization;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Platform;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Identity;
using BackupPlatform.SecretProviders.Abstractions;

namespace BackupPlatform.Api.Endpoints;

public sealed class TenantRecoveryKeyRequest
{
    public string? PublicKeyPem { get; init; }
}

public sealed record PlatformRecoveryResponse(string State, string? KeyId, int? KeyVersion);

public sealed record TenantRecoveryKeyResponse(string KeyId, int KeyVersion, DateTimeOffset CreatedAt);

public sealed record TenantActiveWrapKeyResponse(
    int Version, string KeyId, [property: JsonConverter(typeof(JsonStringEnumConverter<Domain.Backups.TenantWrapKeyState>))] Domain.Backups.TenantWrapKeyState State);

public sealed record TenantEncryptionResponse(PlatformRecoveryResponse PlatformRecovery, TenantRecoveryKeyResponse? TenantRecovery, TenantActiveWrapKeyResponse? WrapKey);

public sealed record PlatformEncryptionStatusResponse(PlatformRecoveryStatusResponse PlatformRecovery);

public sealed record PlatformRecoveryStatusResponse(string State, string? KeyId);

public sealed class IssueRecoveryFileRequest
{
    public string? CurrentPassword { get; init; }
}

public sealed record RecoveryFileResponse(string File, string Code, string KeyId, bool Created);

public sealed record WrapKeyResponse(
    int Version, string KeyId, [property: JsonConverter(typeof(JsonStringEnumConverter<Domain.Backups.TenantWrapKeyState>))] Domain.Backups.TenantWrapKeyState State,
    DateTimeOffset CreatedAt, int ArtifactCount);

public sealed record WrapKeyListResponse(IReadOnlyList<WrapKeyResponse> Items);

public sealed record RotateWrapKeyResponse(WrapKeyResponse Key, WrapKeyResponse? PreviousKey);

public sealed record RetireWrapKeyResponse(WrapKeyResponse Key);

public static class ArtifactEncryptionEndpoints
{
    public static IEndpointRouteBuilder MapArtifactEncryptionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/platform/encryption/status", GetPlatformEncryptionStatus).RequireAuthorization(AuthorizationPolicies.PlatformAdmin).Produces<PlatformEncryptionStatusResponse>();
        endpoints.MapPost("/api/platform/encryption/recovery-file", IssueRecoveryFileAsync).RequireAuthorization(AuthorizationPolicies.PlatformAdmin).Produces<RecoveryFileResponse>();

        var platform = endpoints.MapGroup("/api/platform/tenants/{tenantId:guid}/wrap-keys").RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        platform.MapGet("", ListWrapKeysAsync).Produces<WrapKeyListResponse>();
        platform.MapPost("/rotate", RotateWrapKeyAsync).Produces<RotateWrapKeyResponse>(StatusCodes.Status201Created);
        platform.MapPost("/{version:int}/retire", RetireWrapKeyAsync).Produces<RetireWrapKeyResponse>();

        var tenant = endpoints.MapTenantGroup("/encryption");
        tenant.MapGet("", GetTenantEncryptionAsync).Produces<TenantEncryptionResponse>();
        tenant.MapPut("/recovery-key", SetRecoveryKeyAsync).Produces<TenantEncryptionResponse>();
        tenant.MapDelete("/recovery-key", RemoveRecoveryKeyAsync);
        return endpoints;
    }

    private static WrapKeyResponse ToResponse(TenantWrapKeyView key) => new(key.Version, key.KeyId, key.State, key.CreatedAt, key.ArtifactCount);

    private static async Task<IResult> GetPlatformEncryptionStatus(IPlatformRecoveryKeyProvider recovery, CancellationToken cancellationToken)
    {
        var (state, key) = await PlatformRecoveryStateAsync(recovery, cancellationToken);
        return Results.Ok(new PlatformEncryptionStatusResponse(new PlatformRecoveryStatusResponse(state, key?.KeyId)));
    }

    private static async Task<(string State, PlatformRecoveryKey? Key)> PlatformRecoveryStateAsync(IPlatformRecoveryKeyProvider recovery, CancellationToken cancellationToken)
    {
        try
        {
            var key = await recovery.GetAsync(cancellationToken);
            return key is null ? ("not_configured", null) : ("configured", key);
        }
        catch (SecretUnavailableException)
        {
            return ("unavailable", null);
        }
    }

    private static async Task<IResult> IssueRecoveryFileAsync(IssueRecoveryFileRequest? request, HttpContext context, IIdentityStore identityStore, PasswordHashService passwordHasher,
        ILoginThrottle throttle, BackupPlatform.Api.Backups.PlatformMasterKeyService masterKey, CancellationToken cancellationToken)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out _) || userId is not { } user) return Results.Unauthorized();
        if (string.IsNullOrWhiteSpace(request?.CurrentPassword))
            return Results.Json(new { error = "current_password_required" }, statusCode: StatusCodes.Status400BadRequest);
        var credential = await identityStore.FindCredentialByUserIdAsync(user, cancellationToken);
        if (credential is null) return Results.Unauthorized();
        var account = credential.NormalizedLoginIdentifier;
        var ip = context.Connection.RemoteIpAddress?.ToString();
        if (await throttle.RetryAfterAsync("login", account, ip, cancellationToken) is { } wait)
        {
            context.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Results.Json(new { error = "too_many_attempts" }, statusCode: StatusCodes.Status429TooManyRequests);
        }
        if (passwordHasher.Verify(user, credential.PasswordHash, request.CurrentPassword) == Microsoft.AspNetCore.Identity.PasswordVerificationResult.Failed)
        {
            await throttle.FailedAsync("login", account, ip, cancellationToken);
            return Results.Json(new { error = "current_password_incorrect" }, statusCode: StatusCodes.Status400BadRequest);
        }
        await throttle.SucceededAsync("login", account, ip, cancellationToken);
        try
        {
            var handover = await masterKey.IssueAsync(user, cancellationToken);
            return Results.Ok(new RecoveryFileResponse(handover.File, handover.Code, handover.KeyId, handover.Created));
        }
        catch (SecretUnavailableException)
        {
            return Results.Json(new { error = "platform_recovery_unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static IResult TenantNotFound() => Results.NotFound(new { error = "tenant_not_found" });

    private static async Task<IResult> ListWrapKeysAsync(Guid tenantId, IPlatformAdministrationStore tenants, ITenantWrapKeyPlatformStore keys, CancellationToken cancellationToken)
    {
        if (await tenants.GetTenantAsync(new TenantId(tenantId), cancellationToken) is null) return TenantNotFound();
        return Results.Ok(new WrapKeyListResponse((await keys.ListAsync(new TenantId(tenantId), cancellationToken)).Select(ToResponse).ToList()));
    }

    private static async Task<IResult> RotateWrapKeyAsync(Guid tenantId, ICurrentUser user, IPlatformAdministrationStore tenants, ITenantWrapKeyPlatformStore keys, CancellationToken cancellationToken)
    {
        if (await tenants.GetTenantAsync(new TenantId(tenantId), cancellationToken) is null) return TenantNotFound();
        var rotation = await keys.RotateAsync(new TenantId(tenantId), user.UserId!, cancellationToken);
        return Results.Json(new RotateWrapKeyResponse(ToResponse(rotation.Key), rotation.PreviousKey is null ? null : ToResponse(rotation.PreviousKey)), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> RetireWrapKeyAsync(Guid tenantId, int version, ICurrentUser user, IPlatformAdministrationStore tenants, ITenantWrapKeyPlatformStore keys,
        CancellationToken cancellationToken)
    {
        if (await tenants.GetTenantAsync(new TenantId(tenantId), cancellationToken) is null) return TenantNotFound();
        var result = await keys.RetireAsync(new TenantId(tenantId), version, user.UserId!, cancellationToken);
        return result.Outcome switch
        {
            TenantWrapKeyRetireOutcome.Retired => Results.Ok(new RetireWrapKeyResponse(ToResponse(result.Key!))),
            TenantWrapKeyRetireOutcome.NotFound => Results.NotFound(new { error = "key_not_found" }),
            TenantWrapKeyRetireOutcome.ActiveKey => Results.Conflict(new { error = "cannot_retire_active_key" }),
            _ => Results.Conflict(new { error = "already_retired" })
        };
    }

    private static async Task<IResult> GetTenantEncryptionAsync(ITenantContext tenant, ITenantWrapKeyStore keys, ITenantRecoveryKeyStore recovery, IPlatformRecoveryKeyProvider platform,
        CancellationToken cancellationToken) => Results.Ok(await ViewAsync(tenant.TenantId!, keys, recovery, platform, cancellationToken));

    private static async Task<IResult> SetRecoveryKeyAsync(TenantRecoveryKeyRequest? request, ITenantContext tenant, ICurrentUser user, ITenantWrapKeyStore keys, ITenantRecoveryKeyStore recovery,
        IPlatformRecoveryKeyProvider platform, CancellationToken cancellationToken)
    {
        try
        {
            await recovery.SetAsync(tenant.TenantId!, user.UserId!, request?.PublicKeyPem ?? string.Empty, cancellationToken);
        }
        catch (InvalidRecoveryKeyException exception)
        {
            return Results.BadRequest(new { error = "invalid_recovery_key", code = exception.Code });
        }
        return Results.Ok(await ViewAsync(tenant.TenantId!, keys, recovery, platform, cancellationToken));
    }

    private static async Task<IResult> RemoveRecoveryKeyAsync(ITenantContext tenant, ICurrentUser user, ITenantRecoveryKeyStore recovery, CancellationToken cancellationToken)
    {
        await recovery.RemoveAsync(tenant.TenantId!, user.UserId!, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<TenantEncryptionResponse> ViewAsync(TenantId tenantId, ITenantWrapKeyStore keys, ITenantRecoveryKeyStore recovery, IPlatformRecoveryKeyProvider platform, CancellationToken cancellationToken)
    {
        var tenantKey = await recovery.GetAsync(tenantId, cancellationToken);
        var active = (await keys.ListAsync(tenantId, cancellationToken)).FirstOrDefault(key => key.State == Domain.Backups.TenantWrapKeyState.Active);
        var (platformState, platformKey) = await PlatformRecoveryStateAsync(platform, cancellationToken);
        return new TenantEncryptionResponse(
            new PlatformRecoveryResponse(platformState, platformKey?.KeyId, platformKey?.Version),
            tenantKey is null ? null : new TenantRecoveryKeyResponse(tenantKey.KeyId, tenantKey.Version, tenantKey.CreatedAt),
            active is null ? null : new TenantActiveWrapKeyResponse(active.Version, active.KeyId, active.State));
    }
}
