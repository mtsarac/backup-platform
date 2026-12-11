using System.Security.Cryptography;
using System.Text;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Notifications;

namespace BackupPlatform.Notifications;

public enum RecipientAction
{
    Confirm = 1,
    Unsubscribe = 2
}

public sealed record RecipientClaim(TenantId TenantId, Guid ChannelId, RecipientAction Action, string TargetFingerprint);

public interface IRecipientTokens
{
    string Issue(RecipientClaim claim);

    RecipientClaim? Read(string? token);
}

public static class RecipientLinks
{
    public static string Fingerprint(string target) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target.ToLowerInvariant())))[..16];

    public static string Route(RecipientAction action) => action == RecipientAction.Confirm ? "confirm" : "unsubscribe";

    public static string PageUrl(NotificationOptions options, RecipientAction action, string token) =>
        $"{options.PublicBaseUrl!.TrimEnd('/')}/api/notifications/recipient/{Route(action)}#token={Uri.EscapeDataString(token)}";

    public static string OneClickUrl(NotificationOptions options, string token) =>
        $"{options.PublicBaseUrl!.TrimEnd('/')}/api/notifications/recipient/{Route(RecipientAction.Unsubscribe)}?token={Uri.EscapeDataString(token)}";
}

public enum RecipientOutcome
{
    Invalid,
    Confirmed,
    Unsubscribed,
    Gone
}

public sealed class NotificationRecipientService(INotificationStore store, IRecipientTokens tokens, TimeProvider time)
{
    private static readonly NotificationActor Recipient = new(UserId.System, AuditActorKind.Anonymous);

    public RecipientClaim? Inspect(string? token) => tokens.Read(token);

    public async Task<RecipientOutcome> ApplyAsync(string? token, CancellationToken cancellationToken)
    {
        if (tokens.Read(token) is not { } claim) return RecipientOutcome.Invalid;
        var now = time.GetUtcNow();
        var stale = false;
        var result = await store.MutateChannelAsync(claim.TenantId, claim.ChannelId, Recipient, channel =>
        {
            if (channel.Kind != NotificationChannelKind.Email || RecipientLinks.Fingerprint(channel.NormalizedTarget) != claim.TargetFingerprint)
            {
                stale = true;
                return null;
            }
            if (claim.Action == RecipientAction.Confirm && channel.UnsubscribedAt is not null)
            {
                stale = true;
                return null;
            }
            return claim.Action == RecipientAction.Confirm
                ? channel.ConfirmRecipient(now) ? new ChannelChange(NotificationAuditActions.ChannelRecipientConfirmed) : null
                : channel.Unsubscribe(now) ? new ChannelChange(NotificationAuditActions.ChannelRecipientUnsubscribed) : null;
        }, cancellationToken);
        if (stale || result.Outcome is NotificationOutcome.NotFound) return RecipientOutcome.Gone;
        if (result.Outcome is not (NotificationOutcome.Changed or NotificationOutcome.Unchanged)) return RecipientOutcome.Invalid;
        return claim.Action == RecipientAction.Confirm ? RecipientOutcome.Confirmed : RecipientOutcome.Unsubscribed;
    }
}
