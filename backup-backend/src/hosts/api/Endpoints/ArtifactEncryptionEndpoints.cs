using System.Text.Json.Serialization;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Platform;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Api.Endpoints;

public sealed class TenantRecoveryKeyRequest
{
    public string? PublicKeyPem { get; init; }
}

public sealed record PlatformRecoveryResponse(bool Configured, string? KeyId, int? KeyVersion);

public sealed record TenantRecoveryKeyResponse(string KeyId, int KeyVersion, DateTimeOffset CreatedAt);

public sealed record TenantActiveWrapKeyResponse(
    int Version, string KeyId, [property: JsonConverter(typeof(JsonStringEnumConverter<Domain.Backups.TenantWrapKeyState>))] Domain.Backups.TenantWrapKeyState State);

public sealed record TenantEncryptionResponse(PlatformRecoveryResponse PlatformRecovery, TenantRecoveryKeyResponse? TenantRecovery, TenantActiveWrapKeyResponse? WrapKey);

public sealed record PlatformEncryptionStatusResponse(PlatformRecoveryStatusResponse PlatformRecovery);

public sealed record PlatformRecoveryStatusResponse(bool Configured, string? KeyId);

public sealed record WrapKeyResponse(
    int Version, string KeyId, [property: JsonConverter(typeof(JsonStringEnumConverter<Domain.Backups.TenantWrapKeyState>))] Domain.Backups.TenantWrapKeyState State,
    DateTimeOffset CreatedAt, int ArtifactCount);

public sealed record WrapKeyListResponse(IReadOnlyList<WrapKeyResponse> Items);

public sealed record RotateWrapKeyResponse(WrapKeyResponse Key, WrapKeyResponse? PreviousKey);

public sealed record RetireWrapKeyResponse(WrapKeyResponse Key);

/// <summary>
/// Artifact encryption key administration. Wrap key rotation and retirement are PlatformAdmin-only (the tenant never handles its wrap key); the tenant's own
/// recovery recipient is managed by its Owners and Admins. Nothing here ever returns key material: only ids, versions, states and counts.
/// </summary>
public static class ArtifactEncryptionEndpoints
{
    public static IEndpointRouteBuilder MapArtifactEncryptionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/platform/encryption/status", GetPlatformEncryptionStatus).RequireAuthorization(AuthorizationPolicies.PlatformAdmin).Produces<PlatformEncryptionStatusResponse>();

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

    private static IResult GetPlatformEncryptionStatus(ArtifactRecoveryOptions platform) =>
        Results.Ok(new PlatformEncryptionStatusResponse(new PlatformRecoveryStatusResponse(platform.PlatformRecovery is not null, platform.PlatformRecovery?.KeyId)));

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

    private static async Task<IResult> GetTenantEncryptionAsync(ITenantContext tenant, ITenantWrapKeyStore keys, ITenantRecoveryKeyStore recovery, ArtifactRecoveryOptions platform,
        CancellationToken cancellationToken) => Results.Ok(await ViewAsync(tenant.TenantId!, keys, recovery, platform, cancellationToken));

    private static async Task<IResult> SetRecoveryKeyAsync(TenantRecoveryKeyRequest? request, ITenantContext tenant, ICurrentUser user, ITenantWrapKeyStore keys, ITenantRecoveryKeyStore recovery,
        ArtifactRecoveryOptions platform, CancellationToken cancellationToken)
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

    private static async Task<TenantEncryptionResponse> ViewAsync(TenantId tenantId, ITenantWrapKeyStore keys, ITenantRecoveryKeyStore recovery, ArtifactRecoveryOptions platform, CancellationToken cancellationToken)
    {
        var tenantKey = await recovery.GetAsync(tenantId, cancellationToken);
        var active = (await keys.ListAsync(tenantId, cancellationToken)).FirstOrDefault(key => key.State == Domain.Backups.TenantWrapKeyState.Active);
        return new TenantEncryptionResponse(
            new PlatformRecoveryResponse(platform.PlatformRecovery is not null, platform.PlatformRecovery?.KeyId, platform.PlatformRecovery?.Version),
            tenantKey is null ? null : new TenantRecoveryKeyResponse(tenantKey.KeyId, tenantKey.Version, tenantKey.CreatedAt),
            active is null ? null : new TenantActiveWrapKeyResponse(active.Version, active.KeyId, active.State));
    }
}
