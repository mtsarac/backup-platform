using BackupPlatform.Application.Backups;
using System.Text.Json.Serialization;
using BackupPlatform.Api.Monitoring;
using BackupPlatform.Application.Monitoring;
using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Api.Flags;
using BackupPlatform.Contracts.Flags;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Platform;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Notifications;

namespace BackupPlatform.Api.Endpoints;

public sealed class NotificationPolicyRequest
{
    public bool? Enabled { get; init; }
    public IReadOnlyList<string>? EventTypes { get; init; }
    public string? MinimumSeverity { get; init; }
    public IReadOnlyList<string>? ChannelKinds { get; init; }
    public bool? RecoveryNotifications { get; init; }
    public int? StaleAfterHours { get; init; }
    public int? AgentOfflineAfterMinutes { get; init; }
    public int? ReminderIntervalHours { get; init; }
    public int? MaxNotificationsPerHour { get; init; }
}

public sealed class CreateNotificationChannelRequest
{
    public string? Kind { get; init; }
    public string? Name { get; init; }
    public string? Target { get; init; }
    public string? Authentication { get; init; }
    public string? Secret { get; init; }
}

public sealed class UpdateNotificationChannelRequest
{
    public string? Name { get; init; }
    public string? Target { get; init; }
    public string? Authentication { get; init; }
}

public sealed class NotificationSecretRequest
{
    public string? Value { get; init; }
}

public sealed class NotificationHistoryRetentionRequest
{
    public int? RetentionDays { get; init; }
}


public sealed class EmailTransportRequest
{
    public bool? Enabled { get; init; }
    public string? Host { get; init; }
    public int? Port { get; init; }
    public string? Security { get; init; }
    public string? Username { get; init; }
    public string? FromAddress { get; init; }
    public string? FromName { get; init; }
    public string? Version { get; init; }
}

public sealed class SmsTransportRequest
{
    public bool? Enabled { get; init; }
    public string? Provider { get; init; }
    public string? Endpoint { get; init; }
    public string? Authentication { get; init; }
    public string? Username { get; init; }
    public string? HeaderName { get; init; }
    public string? Sender { get; init; }
    public string? Version { get; init; }
}

public sealed class WebhookTransportRequest
{
    public bool? Enabled { get; init; }
    public string? Endpoint { get; init; }
    public string? Authentication { get; init; }
}

public sealed record NotificationChannelListResponse(IReadOnlyList<NotificationChannelView> Items);

public sealed record NotificationTransportAvailability(bool Available);

public sealed record NotificationTransportsAvailability(NotificationTransportAvailability Email, NotificationTransportAvailability Sms);

public sealed record NotificationPolicyResponse(
    bool Enabled, IReadOnlyList<string> EventTypes, string MinimumSeverity, IReadOnlyList<string> ChannelKinds, bool RecoveryNotifications,
    int StaleAfterHours, int AgentOfflineAfterMinutes, int ReminderIntervalHours, int MaxNotificationsPerHour, DateTimeOffset? UpdatedAt,
    NotificationTransportsAvailability Transports);

public sealed record NotificationTestResponse(Guid DeliveryId);

public sealed record EmailTransportResponse(
    bool Enabled, bool Configured, string? Host, int? Port, string Security, string? Username, string? FromAddress, string? FromName,
    bool HasSecret, DateTimeOffset? SecretUpdatedAt, DateTimeOffset? UpdatedAt, string? Version = null);

public sealed record SmsTransportResponse(
    bool Enabled, bool Configured, string Provider, string? Endpoint, string Authentication, string? Username, string? HeaderName, string? Sender,
    bool HasSecret, DateTimeOffset? SecretUpdatedAt, DateTimeOffset? UpdatedAt, string? Version = null);

public sealed record WebhookTransportResponse(
    bool Enabled, bool Configured, string? Endpoint, string Authentication, bool HasSecret, DateTimeOffset? SecretUpdatedAt, DateTimeOffset? UpdatedAt);

public sealed record NotificationTransportsResponse(
    EmailTransportResponse Email,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SmsTransportResponse? Sms = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WebhookTransportResponse? Webhook = null);

public sealed record FailedDeliveryResponse(
    Guid Id, Guid TenantId, Guid EventId, string EventType, string Phase, string Severity, string? SubjectKind, string? SubjectName,
    string ChannelKind, string ChannelName, string TargetDisplay, int Attempts, string? ErrorCode, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt, DateTimeOffset? NextAttemptAt);

public sealed record NotificationHistoryRetentionResponse(int RetentionDays);

public static class NotificationEndpoints
{
    public static IEndpointRouteBuilder MapNotificationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var tenant = endpoints.MapTenantGroup("/notifications");
        tenant.AddEndpointFilter(async (context, next) =>
        {
            var services = context.HttpContext.RequestServices;
            var flags = services.GetRequiredService<FeatureFlags>();
            if (!flags.IsEnabled(Features.Sms) && Guid.TryParse(context.HttpContext.Request.RouteValues["id"]?.ToString(), out var id))
            {
                var tenantId = services.GetRequiredService<ITenantContext>().TenantId!;
                var channel = await services.GetRequiredService<NotificationAdministrationService>().GetChannelAsync(tenantId, id, context.HttpContext.RequestAborted);
                if (channel is not null && SmsOff(flags, channel.Kind)) return FeatureDisabled;
            }
            return await next(context);
        });
        tenant.MapGet("/policy", GetPolicyAsync).Produces<NotificationPolicyResponse>();
        tenant.MapPut("/policy", PutPolicyAsync).Produces<NotificationPolicyResponse>();
        tenant.MapGet("/channels", ListChannelsAsync).Produces<NotificationChannelListResponse>();
        tenant.MapPost("/channels", CreateChannelAsync).Produces<NotificationChannelView>(StatusCodes.Status201Created);
        tenant.MapGet("/channels/{id:guid}", GetChannelAsync).Produces<NotificationChannelView>();
        tenant.MapPut("/channels/{id:guid}", UpdateChannelAsync).Produces<NotificationChannelView>();
        tenant.MapPut("/channels/{id:guid}/secret", SetSecretAsync).Produces<NotificationChannelView>();
        tenant.MapDelete("/channels/{id:guid}/secret", ClearSecretAsync).Produces<NotificationChannelView>();
        tenant.MapPost("/channels/{id:guid}/enable", (Guid id, ITenantContext t, ICurrentUser u, NotificationAdministrationService s, CancellationToken c) => ToggleAsync(id, true, t, u, s, c)).Produces<NotificationChannelView>();
        tenant.MapPost("/channels/{id:guid}/disable", (Guid id, ITenantContext t, ICurrentUser u, NotificationAdministrationService s, CancellationToken c) => ToggleAsync(id, false, t, u, s, c)).Produces<NotificationChannelView>();
        tenant.MapDelete("/channels/{id:guid}", DeleteChannelAsync);
        tenant.MapPost("/channels/{id:guid}/test", TestChannelAsync).Produces<NotificationTestResponse>(StatusCodes.Status202Accepted);
        tenant.MapGet("/deliveries", ListDeliveriesAsync).WithListQuery().Produces<PagedResult<NotificationDeliveryView>>();

        var platform = endpoints.MapGroup("/api/platform/notification-transports").RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        platform.MapGet("", ListTransportsAsync).Produces<NotificationTransportsResponse>();
        platform.MapPut("/email", PutEmailTransportAsync).Produces<EmailTransportResponse>().Produces(StatusCodes.Status400BadRequest).Produces(StatusCodes.Status409Conflict);
        platform.MapPut("/sms", PutSmsTransportAsync).Produces<SmsTransportResponse>().Produces(StatusCodes.Status400BadRequest).Produces(StatusCodes.Status409Conflict);
        platform.MapPut("/email/secret", (NotificationSecretRequest r, FeatureFlags f, ICurrentUser u, NotificationTransportService s, CancellationToken c) => SetTransportSecretAsync(NotificationTransports.Email, r, f, u, s, c)).Produces<EmailTransportResponse>();
        platform.MapDelete("/email/secret", (FeatureFlags f, ICurrentUser u, NotificationTransportService s, CancellationToken c) => ClearTransportSecretAsync(NotificationTransports.Email, f, u, s, c)).Produces<EmailTransportResponse>();
        platform.MapPut("/sms/secret", (NotificationSecretRequest r, FeatureFlags f, ICurrentUser u, NotificationTransportService s, CancellationToken c) => SetTransportSecretAsync(NotificationTransports.Sms, r, f, u, s, c)).Produces<SmsTransportResponse>();
        platform.MapPut("/webhook", PutWebhookTransportAsync).Produces<WebhookTransportResponse>();
        platform.MapPost("/webhook/test", TestWebhookTransportAsync).Produces<NotificationTestResponse>(StatusCodes.Status202Accepted);
        platform.MapDelete("/sms/secret", (FeatureFlags f, ICurrentUser u, NotificationTransportService s, CancellationToken c) => ClearTransportSecretAsync(NotificationTransports.Sms, f, u, s, c)).Produces<SmsTransportResponse>();
        platform.MapPut("/webhook/secret", (NotificationSecretRequest r, FeatureFlags f, ICurrentUser u, NotificationTransportService s, CancellationToken c) => SetTransportSecretAsync(NotificationTransports.Webhook, r, f, u, s, c)).Produces<WebhookTransportResponse>();
        platform.MapDelete("/webhook/secret", (FeatureFlags f, ICurrentUser u, NotificationTransportService s, CancellationToken c) => ClearTransportSecretAsync(NotificationTransports.Webhook, f, u, s, c)).Produces<WebhookTransportResponse>();
        platform.MapPut("/{key}/secret", SetTransportSecretAsync).Produces(StatusCodes.Status400BadRequest);
        platform.MapDelete("/{key}/secret", ClearTransportSecretAsync).Produces(StatusCodes.Status400BadRequest);
        var administration = endpoints.MapGroup("/api/platform/notifications").RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        administration.MapGet("/deliveries/failed", ListFailedDeliveriesAsync).WithListQuery().Produces<PagedResult<FailedDeliveryResponse>>();
        administration.MapPost("/deliveries/{id:guid}/retry", RetryDeliveryAsync);
        administration.MapGet("/history-retention", GetHistoryRetentionAsync).Produces<NotificationHistoryRetentionResponse>();
        administration.MapPut("/history-retention", PutHistoryRetentionAsync).Produces<NotificationHistoryRetentionResponse>();
        return endpoints;
    }


    private static NotificationActor TenantActor(ICurrentUser user) => new(user.UserId!, AuditActorKind.UserAdmin);

    private static NotificationActor PlatformActor(ICurrentUser user) => new(user.UserId!, AuditActorKind.PlatformAdmin);

    private static async Task<IResult> GuardAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (InvalidNotificationException exception)
        {
            return Results.BadRequest(new { error = "invalid_request", field = exception.Field, code = exception.Code });
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { error = "invalid_request", field = "request", code = "invalid_value" });
        }
    }

    private static bool SmsOff(FeatureFlags flags, string? name) => string.Equals(name, NotificationTransports.Sms, StringComparison.OrdinalIgnoreCase) && !flags.IsEnabled(Features.Sms);

    private static IResult FeatureDisabled => Results.NotFound(new { error = "feature_disabled" });
    private static IResult VersionRequired() => Results.BadRequest(new { error = "invalid_request", field = "version", code = "version_required", message = "Send the current version from the transport answer." });

    private static IResult Failure(NotificationOutcome outcome) => outcome switch
    {
        NotificationOutcome.NotFound => Results.NotFound(new { error = "notification_channel_not_found" }),
        NotificationOutcome.TenantNotFound => Results.NotFound(new { error = "tenant_not_found" }),
        NotificationOutcome.NameTaken => Results.Conflict(new { error = "notification_channel_name_taken" }),
        NotificationOutcome.TargetTaken => Results.Conflict(new { error = "notification_channel_target_taken" }),
        NotificationOutcome.LimitReached => Results.Conflict(new { error = "notification_channel_limit_reached" }),
        NotificationOutcome.TestRateLimited => Results.Conflict(new { error = "notification_test_rate_limited" }),
        NotificationOutcome.TransportNotConfigured => Results.Conflict(new { error = "transport_not_configured" }),
        NotificationOutcome.ConcurrentUpdate => Results.Conflict(new { error = "concurrent_update" }),
        NotificationOutcome.VersionConflict => Results.Conflict(new { error = "setting_changed" }),
        _ => Results.Problem(statusCode: StatusCodes.Status500InternalServerError)
    };

    private static IResult Respond(NotificationResult<NotificationChannelView> result, bool created = false) =>
        !result.Succeeded ? Failure(result.Outcome)
        : created ? Results.Json(result.Value!, statusCode: StatusCodes.Status201Created)
        : Results.Ok(result.Value!);


    private static async Task<IResult> GetPolicyAsync(FeatureFlags flags, ITenantContext tenant, NotificationAdministrationService service, CancellationToken cancellationToken) =>
        await service.GetPolicyAsync(tenant.TenantId!, cancellationToken) is { } view ? Results.Ok(ToResponse(view, flags)) : Failure(NotificationOutcome.TenantNotFound);

    private static Task<IResult> PutPolicyAsync(NotificationPolicyRequest request, FeatureFlags flags, ITenantContext tenant, ICurrentUser user, NotificationAdministrationService service, CancellationToken cancellationToken) =>
        (request.EventTypes?.Contains(NotificationEventTypes.BackupSizeAnomaly) == true && !flags.IsEnabled(Features.SizeAnomaly)) || request.ChannelKinds?.Any(kind => SmsOff(flags, kind)) == true ? Task.FromResult(FeatureDisabled) : GuardAsync(async () =>
        {
            var command = new PolicyCommand(
                request.Enabled, request.EventTypes, request.MinimumSeverity, request.ChannelKinds, request.RecoveryNotifications,
                request.StaleAfterHours, request.AgentOfflineAfterMinutes, request.ReminderIntervalHours, request.MaxNotificationsPerHour,
                flags.IsEnabled(Features.SizeAnomaly) ? null : [NotificationEventTypes.BackupSizeAnomaly],
                flags.IsEnabled(Features.Sms) ? null : [NotificationChannelKind.Sms]);
            var result = await service.UpdatePolicyAsync(tenant.TenantId!, command, TenantActor(user), cancellationToken);
            return result.Succeeded ? Results.Ok(ToResponse(result.Value!, flags)) : Failure(result.Outcome);
        });

    private static NotificationPolicyResponse ToResponse(NotificationPolicyView view, FeatureFlags flags) => new(
        view.Enabled, view.EventTypes.Where(type => type != NotificationEventTypes.BackupSizeAnomaly || flags.IsEnabled(Features.SizeAnomaly)).ToList(), view.MinimumSeverity,
        view.ChannelKinds.Where(kind => !SmsOff(flags, kind)).ToList(), view.RecoveryNotifications, view.StaleAfterHours, view.AgentOfflineAfterMinutes,
        view.ReminderIntervalHours, view.MaxNotificationsPerHour, view.UpdatedAt,
        new NotificationTransportsAvailability(new NotificationTransportAvailability(view.EmailAvailable), new NotificationTransportAvailability(flags.IsEnabled(Features.Sms) && view.SmsAvailable)));


    private static async Task<IResult> ListChannelsAsync(FeatureFlags flags, ITenantContext tenant, NotificationAdministrationService service, CancellationToken cancellationToken) =>
        await service.ListChannelsAsync(tenant.TenantId!, cancellationToken) is { } items ? Results.Ok(new NotificationChannelListResponse(items.Where(item => !SmsOff(flags, item.Kind)).ToList())) : Failure(NotificationOutcome.TenantNotFound);

    private static async Task<IResult> GetChannelAsync(Guid id, ITenantContext tenant, NotificationAdministrationService service, CancellationToken cancellationToken) =>
        await service.GetChannelAsync(tenant.TenantId!, id, cancellationToken) is { } view ? Results.Ok(view) : Failure(NotificationOutcome.NotFound);


    private static Task<IResult> CreateChannelAsync(CreateNotificationChannelRequest request, FeatureFlags flags, ITenantContext tenant, ICurrentUser user, NotificationAdministrationService service, CancellationToken cancellationToken) =>
        SmsOff(flags, request.Kind) ? Task.FromResult(FeatureDisabled) : GuardAsync(async () => Respond(await service.CreateChannelAsync(tenant.TenantId!,
            new CreateChannelCommand(request.Kind, request.Name, request.Target, request.Authentication, request.Secret), TenantActor(user), cancellationToken), created: true));

    private static Task<IResult> UpdateChannelAsync(Guid id, UpdateNotificationChannelRequest request, ITenantContext tenant, ICurrentUser user, NotificationAdministrationService service, CancellationToken cancellationToken) =>
        GuardAsync(async () => Respond(await service.UpdateChannelAsync(tenant.TenantId!, id,
            new UpdateChannelCommand(request.Name, request.Target, request.Authentication), TenantActor(user), cancellationToken)));

    private static Task<IResult> SetSecretAsync(Guid id, NotificationSecretRequest request, ITenantContext tenant, ICurrentUser user, NotificationAdministrationService service, CancellationToken cancellationToken) =>
        GuardAsync(async () => Respond(await service.SetSecretAsync(tenant.TenantId!, id, request.Value, TenantActor(user), cancellationToken)));

    private static Task<IResult> ClearSecretAsync(Guid id, ITenantContext tenant, ICurrentUser user, NotificationAdministrationService service, CancellationToken cancellationToken) =>
        GuardAsync(async () => Respond(await service.ClearSecretAsync(tenant.TenantId!, id, TenantActor(user), cancellationToken)));

    private static Task<IResult> ToggleAsync(Guid id, bool enabled, ITenantContext tenant, ICurrentUser user, NotificationAdministrationService service, CancellationToken cancellationToken) =>
        GuardAsync(async () => Respond(await service.SetEnabledAsync(tenant.TenantId!, id, enabled, TenantActor(user), cancellationToken)));

    private static Task<IResult> DeleteChannelAsync(Guid id, ITenantContext tenant, ICurrentUser user, NotificationAdministrationService service, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            var outcome = await service.DeleteChannelAsync(tenant.TenantId!, id, TenantActor(user), cancellationToken);
            return outcome == NotificationOutcome.Changed ? Results.NoContent() : Failure(outcome);
        });

    private static Task<IResult> TestChannelAsync(Guid id, ITenantContext tenant, ICurrentUser user, NotificationAdministrationService service, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            var result = await service.RequestTestAsync(tenant.TenantId!, id, TenantActor(user), cancellationToken);
            return result.Succeeded ? Results.Json(new NotificationTestResponse(result.Value!.DeliveryId), statusCode: StatusCodes.Status202Accepted) : Failure(result.Outcome);
        });


    private static Task<IResult> ListDeliveriesAsync(
        string? status, string? kind, string? eventType, [AsParameters] ListParams list, ITenantContext tenant, NotificationAdministrationService service, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            var result = await service.ListDeliveriesAsync(tenant.TenantId!, status, kind, eventType, list.ToQuery(), cancellationToken);
            return Results.Ok(result);
        });

    private static Task<IResult> ListFailedDeliveriesAsync(string? channelKind, string? status, [AsParameters] ListParams list, INotificationStore store, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            var kind = channelKind switch
            {
                null or "all" => (NotificationChannelKind?)null,
                "email" => NotificationChannelKind.Email,
                "webhook" => NotificationChannelKind.Webhook,
                "sms" => NotificationChannelKind.Sms,
                _ => throw new InvalidNotificationException("channelKind", "invalid_value")
            };
            var deliveryStatus = status switch
            {
                null or "failed" => NotificationDeliveryStatus.Failed,
                "suppressed" => NotificationDeliveryStatus.Suppressed,
                "all" => (NotificationDeliveryStatus?)null,
                _ => throw new InvalidNotificationException("status", "invalid_value")
            };
            var result = await store.ListFailedDeliveriesAsync(list.ToQuery(), new DeliveryFilter(deliveryStatus, kind, null), cancellationToken);
            return Results.Ok(new PagedResult<FailedDeliveryResponse>(
                result.Items.Select(row => new FailedDeliveryResponse(
                    row.Delivery.Id, row.Delivery.TenantId.Value, row.Delivery.EventId, row.EventType,
                    row.Phase.ToString().ToLowerInvariant(), row.Severity.ToString().ToLowerInvariant(),
                    row.SubjectKind, row.SubjectName, row.Delivery.ChannelKind.ToString().ToLowerInvariant(),
                    row.Delivery.ChannelName, row.Delivery.TargetDisplay, row.Delivery.AttemptCount,
                    row.Delivery.ErrorCode, row.Delivery.CreatedAt, row.Delivery.CompletedAt, row.Delivery.NextAttemptAt)).ToList(),
                result.TotalCount, result.Page, result.PageSize));
        });

    private static async Task<IResult> RetryDeliveryAsync(Guid id, ICurrentUser user, INotificationStore store, CancellationToken cancellationToken) =>
        await store.RetryFailedDeliveryAsync(id, PlatformActor(user), cancellationToken)
            ? Results.NoContent() : Results.Conflict(new { error = "delivery_not_failed" });

    private static async Task<IResult> GetHistoryRetentionAsync(INotificationStore store, CancellationToken cancellationToken) =>
        Results.Ok(new NotificationHistoryRetentionResponse(await store.GetHistoryRetentionDaysAsync(cancellationToken)));

    private static Task<IResult> PutHistoryRetentionAsync(NotificationHistoryRetentionRequest request, ICurrentUser user, INotificationStore store, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            var days = request.RetentionDays ?? throw new InvalidNotificationException("retentionDays", "required");
            if (days is < 1 or > 36500) throw new InvalidNotificationException("retentionDays", "invalid_value");
            await store.SetHistoryRetentionDaysAsync(days, PlatformActor(user), cancellationToken);
            return Results.Ok(new NotificationHistoryRetentionResponse(days));
        });


    private static async Task<IResult> ListTransportsAsync(FeatureFlags flags, NotificationTransportService service, CancellationToken cancellationToken)
    {
        var transports = await service.ListAsync(cancellationToken);
        return Results.Ok(new NotificationTransportsResponse(ToEmailResponse(transports[0]),
            flags.IsEnabled(Features.Sms) ? ToSmsResponse(transports[1]) : null, ToWebhookResponse(transports[2])));
    }

    private static Task<IResult> PutEmailTransportAsync(EmailTransportRequest request, ICurrentUser user, NotificationTransportService service, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            if (BackupVersion.Parse(request.Version) is not { } version) return VersionRequired();
            var values = new Dictionary<string, string?>
            {
                ["host"] = request.Host, ["port"] = request.Port?.ToString(), ["security"] = request.Security, ["username"] = request.Username,
                ["fromAddress"] = request.FromAddress, ["fromName"] = request.FromName
            };
            var result = await service.UpdateAsync(NotificationTransports.Email, new TransportCommand(request.Enabled ?? throw new InvalidNotificationException("enabled", "required"), values, version), PlatformActor(user), cancellationToken);
            return result.Succeeded ? Results.Ok(ToEmailResponse(result.Value!)) : Failure(result.Outcome);
        });

    private static Task<IResult> PutSmsTransportAsync(SmsTransportRequest request, FeatureFlags flags, ICurrentUser user, NotificationTransportService service, CancellationToken cancellationToken) =>
        !flags.IsEnabled(Features.Sms) ? Task.FromResult(FeatureDisabled) : GuardAsync(async () =>
        {
            var values = new Dictionary<string, string?>
            {
                ["provider"] = request.Provider, ["endpoint"] = request.Endpoint, ["authentication"] = request.Authentication, ["username"] = request.Username,
                ["headerName"] = request.HeaderName, ["sender"] = request.Sender
            };
            if (BackupVersion.Parse(request.Version) is not { } version) return VersionRequired();
            var result = await service.UpdateAsync(NotificationTransports.Sms, new TransportCommand(request.Enabled ?? throw new InvalidNotificationException("enabled", "required"), values, version), PlatformActor(user), cancellationToken);
            return result.Succeeded ? Results.Ok(ToSmsResponse(result.Value!)) : Failure(result.Outcome);
        });

    private static Task<IResult> PutWebhookTransportAsync(WebhookTransportRequest request, ICurrentUser user, NotificationTransportService service, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            var values = new Dictionary<string, string?> { ["endpoint"] = request.Endpoint, ["authentication"] = request.Authentication };
            var result = await service.UpdateAsync(NotificationTransports.Webhook, new TransportCommand(request.Enabled ?? throw new InvalidNotificationException("enabled", "required"), values), PlatformActor(user), cancellationToken);
            return result.Succeeded ? Results.Ok(ToWebhookResponse(result.Value!)) : Failure(result.Outcome);
        });

    private static async Task<IResult> TestWebhookTransportAsync(IPlatformAlertStore alerts, NotificationOptions options, CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        var outcome = await alerts.InSessionAsync(async session =>
        {
            if (NotificationTransportRules.ReadWebhook(await session.GetTransportAsync(NotificationTransports.Webhook)) is not { } webhook) return "not_configured";
            var now = await session.GetNowAsync();
            if (await session.CountTestDeliveriesSinceAsync(now - TimeSpan.FromHours(1)) >= options.TestNotificationsPerChannelPerHour) return "rate_limited";
            session.AddDelivery(new PlatformAlertDelivery(id, "transport:webhook:test", $"test#{Guid.NewGuid():N}",
                NotificationTargets.Display(NotificationChannelKind.Webhook, webhook.Endpoint), PlatformAlertDelivery.WebhookTransport,
                "Test alert", "This is a test webhook from the backup platform.", NotificationSeverity.Info, now));
            return "created";
        }, cancellationToken);
        return outcome switch
        {
            "created" => Results.Json(new NotificationTestResponse(id), statusCode: StatusCodes.Status202Accepted),
            "rate_limited" => Results.Conflict(new { error = "test_rate_limited" }),
            _ => Results.Conflict(new { error = "transport_not_configured" })
        };
    }

    private static Task<IResult> SetTransportSecretAsync(string key, NotificationSecretRequest request, FeatureFlags flags, ICurrentUser user, NotificationTransportService service, CancellationToken cancellationToken) =>
        SmsOff(flags, key) ? Task.FromResult(FeatureDisabled) : GuardAsync(async () => RespondTransport(await service.SetSecretAsync(key, request.Value, PlatformActor(user), cancellationToken)));

    private static Task<IResult> ClearTransportSecretAsync(string key, FeatureFlags flags, ICurrentUser user, NotificationTransportService service, CancellationToken cancellationToken) =>
        SmsOff(flags, key) ? Task.FromResult(FeatureDisabled) : GuardAsync(async () => RespondTransport(await service.ClearSecretAsync(key, PlatformActor(user), cancellationToken)));

    private static IResult RespondTransport(NotificationResult<NotificationTransportView> result) =>
        !result.Succeeded ? Failure(result.Outcome) : Results.Ok(result.Value!.Key switch
        {
            NotificationTransports.Email => (object)ToEmailResponse(result.Value),
            NotificationTransports.Sms => ToSmsResponse(result.Value),
            _ => ToWebhookResponse(result.Value)
        });

    private static EmailTransportResponse ToEmailResponse(NotificationTransportView view)
    {
        string? Value(string key) => view.Configuration.TryGetValue(key, out var value) ? value : null;
        return new EmailTransportResponse(
            view.Enabled, view.Configured, Value("host"), int.TryParse(Value("port"), out var port) ? port : null, Value("security") ?? "starttls",
            Value("username"), Value("fromAddress"), Value("fromName"), view.HasSecret, view.SecretUpdatedAt, view.UpdatedAt, view.Version);
    }

    private static SmsTransportResponse ToSmsResponse(NotificationTransportView view)
    {
        string? Value(string key) => view.Configuration.TryGetValue(key, out var value) ? value : null;
        return new SmsTransportResponse(
            view.Enabled, view.Configured, Value("provider") ?? NotificationTransportRules.GenericHttpProvider, Value("endpoint"), Value("authentication") ?? "none",
            Value("username"), Value("headerName"), Value("sender"), view.HasSecret, view.SecretUpdatedAt, view.UpdatedAt, view.Version);
    }

    private static WebhookTransportResponse ToWebhookResponse(NotificationTransportView view)
    {
        string? Value(string key) => view.Configuration.TryGetValue(key, out var value) ? value : null;
        return new WebhookTransportResponse(
            view.Enabled, view.Configured, Value("endpoint"), Value("authentication") ?? "none", view.HasSecret, view.SecretUpdatedAt, view.UpdatedAt);
    }
}
