using BackupPlatform.Api.Backups;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.StorageProviders.Sftp;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Contracts.Flags;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Storage;
using BackupPlatform.Tenancy;
using System.Text.Json.Serialization;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.AspNetCore.Authorization;

namespace BackupPlatform.Api.Endpoints;

public sealed class CreateStorageConnectionRequest
{
    public string? ProviderType { get; init; }
    public string? Name { get; init; }
    public string? Ownership { get; init; }
    public string? QuotaScope { get; init; }
    public Dictionary<string, string>? Configuration { get; init; }
    public Dictionary<string, string>? Secret { get; init; }
}

public sealed class UpdateStorageConnectionRequest
{
    public string? Name { get; init; }
    public string? QuotaScope { get; init; }
    public Dictionary<string, string>? Configuration { get; init; }
}

public sealed class StorageSecretRequest
{
    public Dictionary<string, string>? Values { get; init; }
}

public sealed record StorageConfigFieldResponse(string Name, string Label, [property: JsonConverter(typeof(JsonStringEnumConverter<StorageFieldKind>))] StorageFieldKind Kind, bool Required, int MaxLength);

public sealed record StorageSecretFieldResponse(string Name, string Label, bool Required);

public sealed record StorageProviderResponse(
    string ProviderType, string DisplayName,
    [property: JsonConverter(typeof(JsonStringEnumConverter<StorageProviderAvailability>))] StorageProviderAvailability Availability,
    [property: JsonConverter(typeof(JsonStringEnumConverter<StorageTopology>))] StorageTopology? Topology,
    [property: JsonConverter(typeof(JsonStringEnumConverter<BackupStorageExecutionLocation>))] BackupStorageExecutionLocation? ExecutionLocation,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<StorageOwnership> SupportedOwnerships, bool TenantCreatable, bool PlatformCreatable, int? MaxConnectionsPerTenant,
    IReadOnlyList<StorageConfigFieldResponse> ConfigFields, IReadOnlyList<StorageSecretFieldResponse> SecretFields,
    [property: JsonConverter(typeof(JsonStringEnumConverter<StorageTestMode>))] StorageTestMode TestMode);

public sealed record StorageTestSummaryResponse(
    [property: JsonConverter(typeof(JsonStringEnumConverter<StorageTestStatus>))] StorageTestStatus Status, string? Code, string Message, DateTimeOffset TestedAt);

public sealed record StorageTestRunResponse(
    [property: JsonConverter(typeof(JsonStringEnumConverter<StorageTestStatus>))] StorageTestStatus Status, string? Code, string Message, DateTimeOffset TestedAt, double DurationMs);
public sealed record SftpFolderEntryResponse(string Name, string Path, bool CanOpen);

public sealed record SftpFolderListingResponse(string LoginFolder, string CurrentFolder, string ResolvedBaseDirectory, IReadOnlyList<SftpFolderEntryResponse> Entries, bool Truncated);

public sealed record CreateSftpFolderRequest(string? Parent, string? Name);

public sealed record StorageConnectionPermissionsResponse(bool CanEdit, bool CanSetQuotaScope, bool CanToggle, bool CanDelete, bool CanManageSecret, bool CanTest);

public sealed record StorageConnectionResponse(
    Guid Id, Guid TenantId, string? TenantName, string Name, string ProviderType, string ProviderDisplayName,
    [property: JsonConverter(typeof(JsonStringEnumConverter<StorageProviderAvailability>))] StorageProviderAvailability Availability,
    StorageOwnership Ownership,
    string QuotaScope, bool Enabled, bool IsDefault, bool AdministrativelyDisabled, bool EffectiveEnabled,
    IReadOnlyList<string> Capabilities, IReadOnlyDictionary<string, string> Configuration, bool HasSecret, IReadOnlyList<string> SecretFieldNames,
    DateTimeOffset? SecretUpdatedAt, StorageTestSummaryResponse? LastTest, int ReplicaCount, long StoredBytes,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? StateChangedAt, StorageConnectionPermissionsResponse Permissions);

public sealed record StorageProvidersResponse(IReadOnlyList<StorageProviderResponse> Items);

public sealed record StorageConnectionsResponse(IReadOnlyList<StorageConnectionResponse> Items);

public sealed record StorageConnectionPageResponse(IReadOnlyList<StorageConnectionResponse> Items, long TotalCount, int Page, int PageSize);

public sealed record StorageConnectionTestResponse(StorageConnectionResponse Connection, StorageTestRunResponse Test);

public sealed record GoogleDriveAuthorizeUrlResponse(string AuthorizationUrl);

public sealed record GoogleDriveDisconnectResponse(bool Disconnected);

public static class StorageConnectionEndpoints
{
    public static IEndpointRouteBuilder MapStorageConnectionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var tenant = endpoints.MapTenantGroup();
        tenant.AddEndpointFilter(async (context, next) =>
        {
            var services = context.HttpContext.RequestServices;
            var flags = services.GetRequiredService<FeatureFlags>();
            if (!flags.IsEnabled(Features.Smb) && Guid.TryParse(context.HttpContext.Request.RouteValues["id"]?.ToString(), out var id))
            {
                var tenantId = services.GetRequiredService<ITenantContext>().TenantId;
                var record = await services.GetRequiredService<IStorageConnectionStore>().FindAsync(id, tenantId, context.HttpContext.RequestAborted);
                if (record is not null && SmbOff(flags, record.Connection.ProviderType)) return FeatureDisabled;
            }
            return await next(context);
        });
        tenant.MapGet("/storage-providers", ListProviders).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<StorageProvidersResponse>();
        tenant.MapGet("/storage-connections", ListForTenantAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<StorageConnectionsResponse>();
        tenant.MapGet("/storage-connections/{id:guid}", GetForTenantAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<StorageConnectionResponse>();
        tenant.MapPost("/storage-connections", CreateForTenantAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<StorageConnectionResponse>(StatusCodes.Status201Created);
        tenant.MapPut("/storage-connections/{id:guid}", UpdateForTenantAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<StorageConnectionResponse>();
        tenant.MapPut("/storage-connections/{id:guid}/secret", SetSecretForTenantAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<StorageConnectionResponse>();
        tenant.MapGet("/storage-connections/{id:guid}/sftp-folders", ListSftpFoldersAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess)
            .RequireRateLimiting(AgentRateLimitOptions.Policies.SftpFolderListing).Produces<SftpFolderListingResponse>();
        tenant.MapPost("/storage-connections/{id:guid}/sftp-folders", CreateSftpFolderAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess)
            .RequireRateLimiting(AgentRateLimitOptions.Policies.SftpFolderListing).Produces<SftpFolderEntryResponse>();
        tenant.MapDelete("/storage-connections/{id:guid}/secret", ClearSecretForTenantAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<StorageConnectionResponse>();
        tenant.MapPost("/storage-connections/{id:guid}/test", TestForTenantAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<StorageConnectionTestResponse>();
        tenant.MapGet("/storage-connections/{id:guid}/capacity", GetCapacityForTenantAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<StorageCapacityResponse>();
        tenant.MapPost("/storage-connections/{id:guid}/probe", ProbeForTenantAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<StorageCapacityResponse>();
        tenant.MapPost("/storage-connections/{id:guid}/enable", async (Guid id, ITenantContext t, ICurrentUser u, ICentralAuthorizationService auth, StorageConnectionService s, CancellationToken c) =>
            await ToggleAsync(await TenantScopeAsync(t, u, auth, c), id, true, u, s, c)).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<StorageConnectionResponse>();
        tenant.MapPost("/storage-connections/{id:guid}/disable", async (Guid id, ITenantContext t, ICurrentUser u, ICentralAuthorizationService auth, StorageConnectionService s, CancellationToken c) =>
            await ToggleAsync(await TenantScopeAsync(t, u, auth, c), id, false, u, s, c)).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<StorageConnectionResponse>();
        tenant.MapDelete("/storage-connections/{id:guid}", DeleteForTenantAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess);
        tenant.MapPost("/storage-connections/{id:guid}/google-drive/authorize-url", GoogleDriveAuthorizeAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<GoogleDriveAuthorizeUrlResponse>();
        tenant.MapPost("/storage-connections/{id:guid}/google-drive/disconnect", GoogleDriveDisconnectAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<GoogleDriveDisconnectResponse>();
        tenant.MapPost("/storage-connections/{id:guid}/google-drive/reconcile", GoogleDriveReconcileAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess);
        tenant.MapGet("/storage-connections/google-drive/callback", GoogleDriveOAuthCallbackAsync).AllowAnonymous();

        var platform = endpoints.MapGroup("/api/platform").RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        platform.AddEndpointFilter(async (context, next) =>
        {
            var services = context.HttpContext.RequestServices;
            var flags = services.GetRequiredService<FeatureFlags>();
            if (!flags.IsEnabled(Features.Smb) && Guid.TryParse(context.HttpContext.Request.RouteValues["id"]?.ToString(), out var id))
            {
                var record = await services.GetRequiredService<IStorageConnectionPlatformStore>().FindAsync(id, null, context.HttpContext.RequestAborted);
                if (record is not null && SmbOff(flags, record.Connection.ProviderType)) return FeatureDisabled;
            }
            return await next(context);
        });
        platform.MapGet("/storage-providers", ListProviders).Produces<StorageProvidersResponse>();
        platform.MapGet("/storage-connections", SearchAsync).WithListQuery().Produces<StorageConnectionPageResponse>();
        platform.MapGet("/tenants/{tenantId:guid}/storage-connections", ListForPlatformAsync).Produces<StorageConnectionsResponse>();
        platform.MapPost("/tenants/{tenantId:guid}/storage-connections", CreateForPlatformAsync).Produces<StorageConnectionResponse>(StatusCodes.Status201Created);
        platform.MapGet("/storage-connections/{id:guid}", GetForPlatformAsync).Produces<StorageConnectionResponse>();
        platform.MapPut("/storage-connections/{id:guid}", UpdateForPlatformAsync).Produces<StorageConnectionResponse>();
        platform.MapPut("/storage-connections/{id:guid}/secret", SetSecretForPlatformAsync).Produces<StorageConnectionResponse>();
        platform.MapDelete("/storage-connections/{id:guid}/secret", ClearSecretForPlatformAsync).Produces<StorageConnectionResponse>();
        platform.MapPost("/storage-connections/{id:guid}/test", TestForPlatformAsync).Produces<StorageConnectionTestResponse>();
        platform.MapGet("/storage-connections/{id:guid}/capacity", GetCapacityForPlatformAsync).Produces<StorageCapacityResponse>();
        platform.MapPost("/storage-connections/{id:guid}/probe", ProbeForPlatformAsync).Produces<StorageCapacityResponse>();
        platform.MapPost("/storage-connections/{id:guid}/enable", (Guid id, ICurrentUser u, StorageConnectionService s, CancellationToken c) =>
            ToggleAsync(StorageScope.Platform, id, true, u, s, c)).Produces<StorageConnectionResponse>();
        platform.MapPost("/storage-connections/{id:guid}/disable", (Guid id, ICurrentUser u, StorageConnectionService s, CancellationToken c) =>
            ToggleAsync(StorageScope.Platform, id, false, u, s, c)).Produces<StorageConnectionResponse>();
        platform.MapDelete("/storage-connections/{id:guid}", DeleteForPlatformAsync);
        endpoints.MapGet("/api/platform/google-drive/oauth/callback", GoogleDriveOAuthCallbackAsync).AllowAnonymous();

        var v1 = endpoints.MapGroup("/api/v1/storage/connections/{id:guid}");
        v1.MapGet("/capacity", GetCapacityV1Async).RequireAuthorization();
        v1.MapPost("/probe", ProbeV1Async).RequireAuthorization();
        return endpoints;
    }


    private static bool SmbOff(FeatureFlags flags, string? providerType) =>
        string.Equals(providerType, StorageProviderTypes.Smb, StringComparison.OrdinalIgnoreCase) && !flags.IsEnabled(Features.Smb);

    private static IResult FeatureDisabled => Results.NotFound(new { error = "feature_disabled" });

    private static IResult ListProviders(StorageConnectionService service, FeatureFlags flags) =>
        Results.Ok(new StorageProvidersResponse(service.Providers.Where(provider => !SmbOff(flags, provider.ProviderType)).Select(ToResponse).ToList()));

    private static async Task<StorageScope> TenantScopeAsync(
        ITenantContext tenant, ICurrentUser user, ICentralAuthorizationService centralAuth, CancellationToken cancellationToken, bool canManage = true)
    {
        var isPlatformAdmin = user.UserId is { } userId && await centralAuth.IsPlatformAdminAsync(userId, cancellationToken);
        return StorageScope.Tenant(tenant.TenantId!, canManage, isPlatformAdmin ? BackupPlatform.Domain.Audit.AuditActorKind.PlatformAdmin : BackupPlatform.Domain.Audit.AuditActorKind.UserAdmin);
    }

    private static async Task<StorageScope> ReadScopeAsync(HttpContext context, ITenantContext tenant, ICurrentUser user, ICentralAuthorizationService centralAuth, IAuthorizationService authorization) =>
        await TenantScopeAsync(tenant, user, centralAuth, context.RequestAborted, (await authorization.AuthorizeAsync(context.User, context, AuthorizationPolicies.TenantAccess)).Succeeded);

    private static async Task<IResult> ToggleAsync(StorageScope scope, Guid id, bool enabled, ICurrentUser user, StorageConnectionService service, CancellationToken cancellationToken) =>
        await GuardAsync(async () => Respond(await service.SetEnabledAsync(scope, id, enabled, user.UserId!, cancellationToken)));

    private static async Task<IResult> GuardAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (InvalidStorageConnectionException exception)
        {
            return Results.BadRequest(new { error = "invalid_request", field = exception.Field, code = exception.Code });
        }
    }

    private static IResult Respond(StorageResult<StorageConnectionView> result, bool created = false)
    {
        if (result.Succeeded)
        {
            return created ? Results.Json(ToResponse(result.Value!), statusCode: StatusCodes.Status201Created) : Results.Ok(ToResponse(result.Value!));
        }
        return Failure(result.Outcome, result.Code);
    }

    private static IResult Failure(StorageConnectionOutcome outcome, string? code) => outcome switch
    {
        StorageConnectionOutcome.NotFound => Results.NotFound(new { error = "storage_connection_not_found" }),
        StorageConnectionOutcome.TenantNotFound => Results.NotFound(new { error = "tenant_not_found" }),
        StorageConnectionOutcome.NameTaken => Results.Conflict(new { error = "storage_connection_name_taken" }),
        StorageConnectionOutcome.LimitReached => Results.Conflict(new { error = "connection_limit_reached" }),
        StorageConnectionOutcome.InUse => Results.Conflict(new { error = "connection_in_use" }),
        StorageConnectionOutcome.ConcurrentUpdate => Results.Conflict(new { error = "concurrent_update" }),
        StorageConnectionOutcome.Rejected when code == StorageRejections.PlatformManagedProvider => Results.Json(new { error = "forbidden", code }, statusCode: StatusCodes.Status403Forbidden),
        StorageConnectionOutcome.Rejected => Results.Conflict(new { error = code ?? "rejected" }),
        _ => Results.Problem(statusCode: StatusCodes.Status500InternalServerError)
    };


    private static async Task<IResult> ListForTenantAsync(HttpContext context, ITenantContext tenant, ICurrentUser user, ICentralAuthorizationService centralAuth, IAuthorizationService authorization, StorageConnectionService service, FeatureFlags flags, CancellationToken cancellationToken)
    {
        var scope = await ReadScopeAsync(context, tenant, user, centralAuth, authorization);
        var items = await service.ListAsync(scope, tenant.TenantId!, cancellationToken);
        return items is null ? Failure(StorageConnectionOutcome.TenantNotFound, null) : Results.Ok(new StorageConnectionsResponse(items.Where(item => !SmbOff(flags, item.ProviderType)).Select(ToResponse).ToList()));
    }

    private static async Task<IResult> GetForTenantAsync(Guid id, HttpContext context, ITenantContext tenant, ICurrentUser user, ICentralAuthorizationService centralAuth, IAuthorizationService authorization, StorageConnectionService service, CancellationToken cancellationToken)
    {
        var view = await service.GetAsync(await ReadScopeAsync(context, tenant, user, centralAuth, authorization), id, cancellationToken);
        return view is null ? Failure(StorageConnectionOutcome.NotFound, null) : Results.Ok(ToResponse(view));
    }

    private static Task<IResult> CreateForTenantAsync(CreateStorageConnectionRequest? request, FeatureFlags flags, ITenantContext tenant, ICurrentUser user, ICentralAuthorizationService centralAuth, StorageConnectionService service, CancellationToken cancellationToken) =>
        SmbOff(flags, request?.ProviderType) ? Task.FromResult(FeatureDisabled) : GuardAsync(async () =>
            Respond(await service.CreateAsync(await TenantScopeAsync(tenant, user, centralAuth, cancellationToken), tenant.TenantId!, ToCommand(request), user.UserId!, cancellationToken), created: true));

    private static Task<IResult> UpdateForTenantAsync(Guid id, UpdateStorageConnectionRequest? request, ITenantContext tenant, ICurrentUser user, ICentralAuthorizationService centralAuth, StorageConnectionService service, CancellationToken cancellationToken) =>
        GuardAsync(async () => Respond(await service.UpdateAsync(await TenantScopeAsync(tenant, user, centralAuth, cancellationToken), id, ToCommand(request), user.UserId!, cancellationToken)));

    private static Task<IResult> SetSecretForTenantAsync(Guid id, StorageSecretRequest? request, ITenantContext tenant, ICurrentUser user, ICentralAuthorizationService centralAuth, StorageConnectionService service, CancellationToken cancellationToken) =>
        GuardAsync(async () => Respond(await service.SetSecretAsync(await TenantScopeAsync(tenant, user, centralAuth, cancellationToken), id, request?.Values, user.UserId!, cancellationToken)));

    private static Task<IResult> ClearSecretForTenantAsync(Guid id, ITenantContext tenant, ICurrentUser user, ICentralAuthorizationService centralAuth, StorageConnectionService service, CancellationToken cancellationToken) =>
        GuardAsync(async () => Respond(await service.ClearSecretAsync(await TenantScopeAsync(tenant, user, centralAuth, cancellationToken), id, user.UserId!, cancellationToken)));

    private static Task<IResult> TestForTenantAsync(Guid id, ITenantContext tenant, ICurrentUser user, ICentralAuthorizationService centralAuth, StorageConnectionService service, CancellationToken cancellationToken) =>
        GuardAsync(async () => RespondTest(await service.TestAsync(await TenantScopeAsync(tenant, user, centralAuth, cancellationToken), id, user.UserId!, cancellationToken)));

    private static async Task<IResult> DeleteForTenantAsync(Guid id, ITenantContext tenant, ICurrentUser user, ICentralAuthorizationService centralAuth, StorageConnectionService service, CancellationToken cancellationToken) =>
        RespondDelete(await service.DeleteAsync(await TenantScopeAsync(tenant, user, centralAuth, cancellationToken), id, user.UserId!, cancellationToken));


    private static async Task<IResult> SearchAsync(
        string? ownership, string? providerType, Guid? tenantId, bool? enabled, [AsParameters] ListParams list, StorageConnectionService service, FeatureFlags flags, CancellationToken cancellationToken)
    {
        StorageOwnership? parsedOwnership = null;
        if (ownership is not null)
        {
            if (!Enum.TryParse<StorageOwnership>(ownership, ignoreCase: false, out var value) || !Enum.IsDefined(value))
            {
                return Results.BadRequest(new { error = "invalid_request", field = "ownership", code = "invalid_value" });
            }
            parsedOwnership = value;
        }
        var filter = new StorageConnectionFilter(parsedOwnership, providerType, tenantId is { } id ? new TenantId(id) : null, enabled, !flags.IsEnabled(Features.Smb));
        var result = await service.SearchAsync(filter, list.ToQuery(), cancellationToken);
        return Results.Ok(new StorageConnectionPageResponse(result.Items.Select(ToResponse).ToList(), result.TotalCount, result.Page, result.PageSize));
    }

    private static async Task<IResult> ListForPlatformAsync(Guid tenantId, StorageConnectionService service, FeatureFlags flags, CancellationToken cancellationToken)
    {
        var items = await service.ListAsync(StorageScope.Platform, new TenantId(tenantId), cancellationToken);
        return items is null ? Failure(StorageConnectionOutcome.TenantNotFound, null) : Results.Ok(new StorageConnectionsResponse(items.Where(item => !SmbOff(flags, item.ProviderType)).Select(ToResponse).ToList()));
    }

    private static Task<IResult> CreateForPlatformAsync(Guid tenantId, CreateStorageConnectionRequest? request, FeatureFlags flags, ICurrentUser user, StorageConnectionService service, CancellationToken cancellationToken) =>
        SmbOff(flags, request?.ProviderType) ? Task.FromResult(FeatureDisabled) : GuardAsync(async () =>
            Respond(await service.CreateAsync(StorageScope.Platform, new TenantId(tenantId), ToCommand(request), user.UserId!, cancellationToken), created: true));

    private static async Task<IResult> GetForPlatformAsync(Guid id, StorageConnectionService service, CancellationToken cancellationToken)
    {
        var view = await service.GetAsync(StorageScope.Platform, id, cancellationToken);
        return view is null ? Failure(StorageConnectionOutcome.NotFound, null) : Results.Ok(ToResponse(view));
    }

    private static Task<IResult> UpdateForPlatformAsync(Guid id, UpdateStorageConnectionRequest? request, ICurrentUser user, StorageConnectionService service, CancellationToken cancellationToken) =>
        GuardAsync(async () => Respond(await service.UpdateAsync(StorageScope.Platform, id, ToCommand(request), user.UserId!, cancellationToken)));

    private static Task<IResult> SetSecretForPlatformAsync(Guid id, StorageSecretRequest? request, ICurrentUser user, StorageConnectionService service, CancellationToken cancellationToken) =>
        GuardAsync(async () => Respond(await service.SetSecretAsync(StorageScope.Platform, id, request?.Values, user.UserId!, cancellationToken)));

    private static Task<IResult> ClearSecretForPlatformAsync(Guid id, ICurrentUser user, StorageConnectionService service, CancellationToken cancellationToken) =>
        GuardAsync(async () => Respond(await service.ClearSecretAsync(StorageScope.Platform, id, user.UserId!, cancellationToken)));

    private static Task<IResult> TestForPlatformAsync(Guid id, ICurrentUser user, StorageConnectionService service, CancellationToken cancellationToken) =>
        GuardAsync(async () => RespondTest(await service.TestAsync(StorageScope.Platform, id, user.UserId!, cancellationToken)));

    private static async Task<IResult> DeleteForPlatformAsync(Guid id, ICurrentUser user, StorageConnectionService service, CancellationToken cancellationToken) =>
        RespondDelete(await service.DeleteAsync(StorageScope.Platform, id, user.UserId!, cancellationToken));


    private static IResult RespondTest(StorageResult<StorageTestOutcome> result) => result.Value is { } outcome
        ? Results.Ok(new StorageConnectionTestResponse(
            ToResponse(outcome.Connection),
            new StorageTestRunResponse(outcome.Test.Status, outcome.Test.Code, outcome.Test.Message, outcome.Test.TestedAt, Math.Round(outcome.DurationMilliseconds, 1))))
        : Failure(result.Outcome, result.Code);

    private static IResult RespondDelete(StorageResult<StorageConnectionView> result) =>
        result.Succeeded ? Results.NoContent() : Failure(result.Outcome, result.Code);

    private static CreateStorageConnectionCommand ToCommand(CreateStorageConnectionRequest? request) =>
        new(request?.ProviderType, request?.Name, request?.Ownership, request?.QuotaScope, request?.Configuration, request?.Secret);

    private static UpdateStorageConnectionCommand ToCommand(UpdateStorageConnectionRequest? request) =>
        new(request?.Name, request?.QuotaScope, request?.Configuration);

    private static StorageProviderResponse ToResponse(StorageProviderDescriptor descriptor) => new(
        descriptor.ProviderType, descriptor.DisplayName, descriptor.Availability, descriptor.Topology, descriptor.ExecutionLocation, descriptor.Capabilities,
        descriptor.SupportedOwnerships.ToList(), descriptor.TenantCreatable, descriptor.PlatformCreatable, descriptor.MaxConnectionsPerTenant,
        descriptor.ConfigFields.Select(field => new StorageConfigFieldResponse(field.Name, field.Label, field.Kind, field.Required, field.MaxLength)).ToList(),
        descriptor.SecretFields.Select(field => new StorageSecretFieldResponse(field.Name, field.Label, field.Required)).ToList(),
        descriptor.TestMode);

    private static StorageConnectionResponse ToResponse(StorageConnectionView view) => new(
        view.Id, view.TenantId, view.TenantName, view.Name, view.ProviderType, view.ProviderDisplayName, view.Availability, view.Ownership,
        view.QuotaScope, view.Enabled, view.IsDefault, view.AdministrativelyDisabled, view.EffectiveEnabled, view.Capabilities, view.Configuration,
        view.HasSecret, view.SecretFieldNames, view.SecretUpdatedAt,
        view.LastTest is null ? null : new StorageTestSummaryResponse(view.LastTest.Status, view.LastTest.Code, view.LastTest.Message, view.LastTest.TestedAt),
        view.ReplicaCount, view.StoredBytes, view.CreatedAt, view.UpdatedAt, view.StateChangedAt,
        new StorageConnectionPermissionsResponse(view.Permissions.CanEdit, view.Permissions.CanSetQuotaScope, view.Permissions.CanToggle, view.Permissions.CanDelete, view.Permissions.CanManageSecret, view.Permissions.CanTest));

    private static async Task<IResult> GoogleDriveAuthorizeAsync(
        Guid id, ITenantContext tenant, ICurrentUser user,
        BackupPlatform.Api.Backups.GoogleDriveOAuthService oauth, CancellationToken cancellationToken)
    {
        try
        {
            var url = await oauth.CreateAuthorizationUrlAsync(tenant.TenantId!, id, user.UserId!.Value, cancellationToken);
            return Results.Ok(new GoogleDriveAuthorizeUrlResponse(url));
        }
        catch (InvalidOperationException)
        {
            return Results.Conflict(new { error = "google_drive_authorization_unavailable" });
        }
    }

    private static async Task<IResult> GoogleDriveDisconnectAsync(
        Guid id, ITenantContext tenant, ICurrentUser user,
        BackupPlatform.Api.Backups.GoogleDriveOAuthService oauth, CancellationToken cancellationToken)
    {
        try
        {
            await oauth.DisconnectAsync(tenant.TenantId!, id, user.UserId!.Value, cancellationToken);
            return Results.Ok(new GoogleDriveDisconnectResponse(true));
        }
        catch (InvalidOperationException)
        {
            return Failure(StorageConnectionOutcome.NotFound, null);
        }
    }

    private static async Task<IResult> GoogleDriveReconcileAsync(
        Guid id, ITenantContext tenant, IStorageConnectionStore store,
        BackupPlatform.SecretProviders.Abstractions.ISecretProvider secrets,
        BackupPlatform.Api.Backups.GoogleDriveConnectionProviderFactory factory, CancellationToken cancellationToken)
    {
        var record = await store.FindAsync(id, tenant.TenantId, cancellationToken);
        if (record is null || record.Connection.TenantId != tenant.TenantId
            || record.Connection.ProviderType != StorageProviderTypes.GoogleDrive)
            return Results.NotFound();
        try
        {
            var provider = (BackupPlatform.StorageProviders.GoogleDrive.GoogleDriveStorageProvider)factory.Create(record.Connection, secrets);
            return Results.Ok(await provider.ReconcileAsync(cancellationToken));
        }
        catch (BackupPlatform.StorageProviders.Abstractions.StorageException exception)
        {
            return Results.UnprocessableEntity(new { error = exception.Kind.ToString() });
        }
    }

    private static async Task<IResult> GoogleDriveOAuthCallbackAsync(
        HttpRequest request,
        BackupPlatform.Api.Backups.GoogleDriveOAuthService oauth,
        Microsoft.Extensions.Options.IOptions<BackupPlatform.Api.Backups.GoogleDrivePlatformOptions> options,
        CancellationToken cancellationToken)
    {
        var code = request.Query["code"].ToString();
        var state = request.Query["state"].ToString();
        var error = request.Query["error"].ToString();
        var result = await oauth.ProcessCallbackAsync(code, state, string.IsNullOrEmpty(error) ? null : error, cancellationToken);

        var html = $$"""
            <!DOCTYPE html>
            <html>
            <head><title>Google Drive Authorization</title></head>
            <body style="font-family:sans-serif;text-align:center;padding:50px;">
            <script>
                if (window.opener) {
                    window.opener.postMessage({
                        type: 'GOOGLE_DRIVE_OAUTH_COMPLETED',
                        success: {{(result.Success ? "true" : "false")}},
                        connectionId: '{{(result.ConnectionId?.ToString("D") ?? "")}}'
                    }, {{MessageTargetOriginScript(options.Value.FrontendOrigin)}});
                    window.close();
                } else {
                    window.location.href = '/';
                }
            </script>
            <h2>{{(result.Success ? "Google Drive bağlantısı başarılı!" : "Bağlantı başarısız")}}</h2>
            <p>{{(result.Success ? "Pencereyi kapatabilirsiniz." : "Google Drive yetkilendirmesi tamamlanamadı. Lütfen tekrar deneyin.")}}</p>
            </body>
            </html>
            """;

        return Results.Content(html, "text/html", System.Text.Encoding.UTF8);
    }

    private static string MessageTargetOriginScript(string? configured) =>
        Uri.TryCreate(configured, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.AbsolutePath == "/" && uri.Query.Length == 0 && uri.Fragment.Length == 0
            ? System.Text.Json.JsonSerializer.Serialize(uri.GetLeftPart(UriPartial.Authority))
            : "window.location.origin";

    private static async Task<IResult> GetCapacityForTenantAsync(
        Guid id, ITenantContext tenant, IStorageConnectionStore store, StorageCapacityProbeService service, CancellationToken cancellationToken)
    {
        if (await store.FindAsync(id, tenant.TenantId!, cancellationToken) is null) return Results.NotFound(new { error = "storage_connection_not_found" });
        var capacity = await service.GetTenantCapacityAsync(tenant.TenantId!, id, cancellationToken);
        return capacity is null ? Results.NoContent() : Results.Ok(capacity);
    }

    private static async Task<IResult> ProbeForTenantAsync(
        Guid id, ITenantContext tenant, StorageCapacityProbeService service, CancellationToken cancellationToken)
    {
        var capacity = await service.ProbeForTenantAsync(tenant.TenantId!, id, cancellationToken);
        return capacity is null ? Results.NotFound(new { error = "storage_connection_not_found" })
            : capacity.Status == "Pending" ? Results.Json(capacity, statusCode: StatusCodes.Status202Accepted) : Results.Ok(capacity);
    }

    private static async Task<IResult> GetCapacityForPlatformAsync(
        Guid id, IStorageConnectionPlatformStore store, StorageCapacityProbeService service, CancellationToken cancellationToken)
    {
        var record = await store.FindAsync(id, null, cancellationToken);
        if (record is null) return Results.NotFound(new { error = "storage_connection_not_found" });
        var capacity = await service.GetCapacityAsync(record.Connection.TenantId, id, cancellationToken);
        return capacity is null ? Results.NoContent() : Results.Ok(capacity);
    }

    private static async Task<IResult> ProbeForPlatformAsync(
        Guid id, IStorageConnectionPlatformStore store, StorageCapacityProbeService service, CancellationToken cancellationToken)
    {
        var record = await store.FindAsync(id, null, cancellationToken);
        if (record is null) return Results.NotFound(new { error = "storage_connection_not_found" });
        var capacity = await service.ProbeAsync(record.Connection.TenantId, id, cancellationToken);
        return capacity is null ? Results.NotFound(new { error = "storage_connection_not_found" })
            : capacity.Status == "Pending" ? Results.Json(capacity, statusCode: StatusCodes.Status202Accepted) : Results.Ok(capacity);
    }

    private static async Task<IResult> GetCapacityV1Async(
        Guid id, ICurrentUser user, TenantResolutionService resolution, HttpContext context, IAuthorizationService authorization,
        IStorageConnectionPlatformStore store, StorageCapacityProbeService service, FeatureFlags flags, CancellationToken cancellationToken)
    {
        if (!user.IsAuthenticated || user.UserId is null) return Results.Unauthorized();
        var record = await store.FindAsync(id, null, cancellationToken);
        if (record is null) return Results.NotFound(new { error = "storage_connection_not_found" });

        if (!await BackupHealthEndpoints.AuthorizeResolvedTenantAsync(record.Connection.TenantId, resolution, context, authorization, cancellationToken))
        {
            return Results.NotFound(new { error = "storage_connection_not_found" });
        }
        if (SmbOff(flags, record.Connection.ProviderType)) return FeatureDisabled;

        var capacity = await service.GetTenantCapacityAsync(record.Connection.TenantId, id, cancellationToken);
        return capacity is null ? Results.NoContent() : Results.Ok(capacity);
    }

    private static async Task<IResult> ProbeV1Async(
        Guid id, ICurrentUser user, TenantResolutionService resolution, HttpContext context, IAuthorizationService authorization,
        IStorageConnectionPlatformStore store, StorageCapacityProbeService service, FeatureFlags flags, CancellationToken cancellationToken)
    {
        if (!user.IsAuthenticated || user.UserId is null) return Results.Unauthorized();
        var record = await store.FindAsync(id, null, cancellationToken);
        if (record is null) return Results.NotFound(new { error = "storage_connection_not_found" });

        if (!await BackupHealthEndpoints.AuthorizeResolvedTenantAsync(record.Connection.TenantId, resolution, context, authorization, cancellationToken))
        {
            return Results.NotFound(new { error = "storage_connection_not_found" });
        }
        if (SmbOff(flags, record.Connection.ProviderType)) return FeatureDisabled;

        var capacity = await service.ProbeForTenantAsync(record.Connection.TenantId, id, cancellationToken);
        return capacity is null ? Results.NotFound(new { error = "storage_connection_not_found" })
            : capacity.Status == "Pending" ? Results.Json(capacity, statusCode: StatusCodes.Status202Accepted) : Results.Ok(capacity);
    }

    private static async Task<SftpStorageProvider?> SftpProviderAsync(
        Guid id, ITenantContext tenant, ICurrentUser user, ICentralAuthorizationService centralAuth,
        IStorageConnectionStore store, SftpConnectionProviderFactory factory, ISecretProvider secrets, CancellationToken cancellationToken)
    {
        var scope = await TenantScopeAsync(tenant, user, centralAuth, cancellationToken);
        var record = await store.FindAsync(id, scope.TenantId, cancellationToken);
        if (record is null || record.Connection.ProviderType != StorageProviderTypes.Sftp) return null;
        if (!scope.CanManage) throw new UnauthorizedAccessException();
        return (SftpStorageProvider)factory.Create(record.Connection, secrets);
    }

    private static IResult MapSftpFailure(StorageException error) => error.Kind switch
    {
        StorageFailureKind.AccessDenied => Results.Json(new { error = "access_denied" }, statusCode: StatusCodes.Status403Forbidden),
        StorageFailureKind.NotFound => Results.Json(new { error = "not_found" }, statusCode: StatusCodes.Status404NotFound),
        StorageFailureKind.AlreadyExists => Results.Json(new { error = "already_exists" }, statusCode: StatusCodes.Status409Conflict),
        _ => Results.Json(new { error = "sftp_unavailable" }, statusCode: StatusCodes.Status502BadGateway)
    };

    private static async Task RecordSftpFolderAuditAsync(PlatformDbContext db, UserId userId, AuditActorKind actorKind, ITenantContext tenant, Guid id, TimeProvider time, CancellationToken cancellationToken)
    {
        db.RecordAudit(AuditEvent.Record(time.GetUtcNow(), userId,
            actorKind, StorageConnectionAuditActions.SftpFolderCreated, tenant.TenantId, StorageConnectionAuditActions.TargetType, id.ToString("D")));
        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task<IResult> ListSftpFoldersAsync(
        Guid id, string? folder, ITenantContext tenant, ICurrentUser user, ICentralAuthorizationService centralAuth,
        IStorageConnectionStore store, SftpConnectionProviderFactory factory, ISecretProvider secrets, CancellationToken cancellationToken)
    {
        SftpStorageProvider provider;
        try { provider = await SftpProviderAsync(id, tenant, user, centralAuth, store, factory, secrets, cancellationToken) ?? null!; }
        catch (UnauthorizedAccessException) { return Results.Forbid(); }
        if (provider is null) return Results.NotFound();
        try
        {
            var listing = await provider.ListFoldersAsync(folder ?? "/", cancellationToken);
            return Results.Ok(new SftpFolderListingResponse(listing.LoginFolder, listing.CurrentFolder, listing.ResolvedBaseDirectory,
                listing.Entries.Select(entry => new SftpFolderEntryResponse(entry.Name, entry.Path, entry.CanOpen)).ToArray(), listing.Truncated));
        }
        catch (ArgumentException) { return Results.BadRequest(new { error = "invalid_request" }); }
        catch (StorageException error) { return MapSftpFailure(error); }
    }

    private static async Task<IResult> CreateSftpFolderAsync(
        Guid id, CreateSftpFolderRequest? request, ITenantContext tenant, ICurrentUser user, ICentralAuthorizationService centralAuth,
        IStorageConnectionStore store, SftpConnectionProviderFactory factory, ISecretProvider secrets,
        PlatformDbContext db, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!user.IsAuthenticated || user.UserId is not { } userId) return Results.Unauthorized();
        SftpStorageProvider provider;
        try { provider = await SftpProviderAsync(id, tenant, user, centralAuth, store, factory, secrets, cancellationToken) ?? null!; }
        catch (UnauthorizedAccessException) { return Results.Forbid(); }
        if (provider is null) return Results.NotFound();
        if (request?.Name is null) return Results.BadRequest(new { error = "invalid_request" });
        var actorKind = await centralAuth.IsPlatformAdminAsync(userId, cancellationToken) ? AuditActorKind.PlatformAdmin : AuditActorKind.UserAdmin;
        try
        {
            var created = await provider.CreateFolderAsync(request.Parent ?? "/", request.Name, cancellationToken);
            await RecordSftpFolderAuditAsync(db, userId, actorKind, tenant, id, time, cancellationToken);
            return Results.Ok(new SftpFolderEntryResponse(created.Name, created.Path, created.CanOpen));
        }
        catch (ArgumentException) { return Results.BadRequest(new { error = "invalid_request" }); }
        catch (StorageException error) { return MapSftpFailure(error); }
    }
}
