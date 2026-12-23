using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.SecretProviders.Abstractions;

namespace BackupPlatform.Notifications.Senders;

public static class WebhookDispatch
{
    public static async Task<SendOutcome> SendAsync(
        NotificationHttpClient http, ISecretProvider secrets, TimeProvider time, string target,
        WebhookAuthentication authentication, string? secretReference, Guid deliveryId, byte[] body, CancellationToken cancellationToken)
    {
        if (NotificationTargets.Normalize(NotificationChannelKind.Webhook, target) is null) return SendOutcome.Permanent("invalid_endpoint");
        using var request = new HttpRequestMessage(HttpMethod.Post, target) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.TryAddWithoutValidation("Idempotency-Key", deliveryId.ToString("D"));
        request.Headers.TryAddWithoutValidation("User-Agent", "BackupPlatform-Notifications/1");
        if (authentication != WebhookAuthentication.None)
        {
            if (secretReference is null) return SendOutcome.Permanent("secret_missing");
            string secret;
            try { secret = (await secrets.ResolveAsync(new SecretReference(secretReference), cancellationToken)).Reveal(); }
            catch (SecretUnavailableException) { return SendOutcome.Permanent("secret_unavailable"); }
            if (authentication == WebhookAuthentication.Bearer)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            }
            else
            {
                var timestamp = time.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
                var signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(timestamp + ".").Concat(body).ToArray()));
                request.Headers.TryAddWithoutValidation("X-Backup-Timestamp", timestamp);
                request.Headers.TryAddWithoutValidation("X-Backup-Signature", "sha256=" + signature);
            }
        }
        return await http.SendAsync(request, cancellationToken);
    }
}
