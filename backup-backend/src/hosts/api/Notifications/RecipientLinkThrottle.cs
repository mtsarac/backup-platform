using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using BackupPlatform.Api.Security;
using BackupPlatform.Notifications;

namespace BackupPlatform.Api.Notifications;

public sealed class RecipientLinkThrottle : IDisposable
{
    private readonly PartitionedRateLimiter<string> _invalid;
    private readonly PartitionedRateLimiter<string> _perToken;

    public RecipientLinkThrottle(NotificationOptions options)
    {
        RetryAfter = options.RecipientLinkWindow;
        _invalid = Create(options.RecipientLinkInvalidPerClient, options.RecipientLinkWindow);
        _perToken = Create(options.RecipientLinkAttemptsPerToken, options.RecipientLinkWindow);
    }

    public TimeSpan RetryAfter { get; }

    public static string ClientKey(HttpContext context) => AgentClientKey.From(context.Connection.RemoteIpAddress);

    public bool IsBlocked(string clientKey) => _invalid.GetStatistics(clientKey)?.CurrentAvailablePermits <= 0;

    public void RecordInvalid(string clientKey) => _invalid.AttemptAcquire(clientKey).Dispose();

    public bool TryAcquire(string token)
    {
        using var lease = _perToken.AttemptAcquire(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))));
        return lease.IsAcquired;
    }

    private static PartitionedRateLimiter<string> Create(int permits, TimeSpan window) =>
        PartitionedRateLimiter.Create<string, string>(key => RateLimitPartition.GetSlidingWindowLimiter(key, _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = window,
            SegmentsPerWindow = 4,
            QueueLimit = 0,
            AutoReplenishment = true
        }));

    public void Dispose()
    {
        _invalid.Dispose();
        _perToken.Dispose();
    }
}
