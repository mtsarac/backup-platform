using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using BackupPlatform.Contracts.Agents;
using Microsoft.AspNetCore.RateLimiting;

namespace BackupPlatform.Api.Security;

public sealed class AgentRateLimitOptions
{
    public TimeSpan Window { get; init; } = TimeSpan.FromMinutes(1);
    public int EnrollmentPerClient { get; init; } = 30;
    public int EnrollmentPerToken { get; init; } = 5;
    public int AuthenticationFailuresPerClient { get; init; } = 30;
    public int HeartbeatPerAgent { get; init; } = 12;
    public int PollPerAgent { get; init; } = 20;
    public int DiscoveryPerAgent { get; init; } = 8;
    public int BrowsePerUser { get; init; } = 240;
    public int DownloadPreparePerUser { get; init; } = 60;
    public int ConnectPerAgent { get; init; } = 20;
    public int PasskeyLoginOptionsPerClient { get; init; } = 30;
    public int DemoRequestsPerClient { get; init; } = 5;
    public int SetupStatusPerClient { get; init; } = 120;
    public int SetupStartPerClient { get; init; } = 10;
    public int SetupFinishPerClient { get; init; } = 10;
    public int FolderListingPerTenant { get; init; } = 30;
    public int ParallelDeletionChecksPerTenant { get; init; } = 2;

    public static class Policies
    {
        public const string Enrollment = "agent-enrollment";
        public const string Heartbeat = "agent-heartbeat";
        public const string Poll = "agent-poll";
        public const string Discovery = "agent-discovery";
        public const string FolderListing = "folder-listing";
        public const string Browse = "tenant-file-browse";
        public const string DownloadPrepare = "tenant-download-prepare";
        public const string CreateDirectory = "file-browse-create-directory";
        public const string Connect = "agent-connect";
        public const string PasskeyLoginOptions = "passkey-login-options";
        public const string DemoRequests = "demo-requests";
        public const string SetupStatus = "setup-status";
        public const string SetupStart = "setup-start";
        public const string SetupFinish = "setup-finish";
        public const string DeletionCheck = "deletion-check";
    }
}

public static class AgentClientKey
{
    public static string From(IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }
        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out _);
        bytes[8..].Clear();
        return new IPAddress(bytes).ToString() + "/64";
    }
}

public sealed class AgentAuthFailureLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<string> _limiter;

    public AgentAuthFailureLimiter(AgentRateLimitOptions options)
    {
        RetryAfter = options.Window;
        _limiter = PartitionedRateLimiter.Create<string, string>(key => RateLimitPartition.GetSlidingWindowLimiter(key, _ =>
            new SlidingWindowRateLimiterOptions
            {
                PermitLimit = options.AuthenticationFailuresPerClient,
                Window = options.Window,
                SegmentsPerWindow = 4,
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    }

    public TimeSpan RetryAfter { get; }

    public bool IsBlocked(string clientKey) => _limiter.GetStatistics(clientKey)?.CurrentAvailablePermits <= 0;

    public void RecordFailure(string clientKey) => _limiter.AttemptAcquire(clientKey).Dispose();

    public void Dispose() => _limiter.Dispose();
}

public sealed class EnrollmentTokenThrottle : IDisposable
{
    private readonly PartitionedRateLimiter<Guid> _limiter;

    public EnrollmentTokenThrottle(AgentRateLimitOptions options)
    {
        RetryAfter = options.Window;
        _limiter = PartitionedRateLimiter.Create<Guid, Guid>(key => RateLimitPartition.GetSlidingWindowLimiter(key, _ =>
            new SlidingWindowRateLimiterOptions
            {
                PermitLimit = options.EnrollmentPerToken,
                Window = options.Window,
                SegmentsPerWindow = 4,
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    }

    public TimeSpan RetryAfter { get; }

    public bool TryAcquire(Guid tokenId)
    {
        using var lease = _limiter.AttemptAcquire(tokenId);
        return lease.IsAcquired;
    }

    public void Dispose() => _limiter.Dispose();
}

public static class AgentRateLimiting
{
    public static IServiceCollection AddAgentRateLimiting(this IServiceCollection services)
    {
        services.AddSingleton(new AgentRateLimitOptions());
        services.AddSingleton<AgentAuthFailureLimiter>();
        services.AddSingleton<EnrollmentTokenThrottle>();
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(AgentRateLimitOptions.Policies.Enrollment, context =>
            {
                var limits = context.RequestServices.GetRequiredService<AgentRateLimitOptions>();
                return RateLimitPartition.GetSlidingWindowLimiter(AgentClientKey.From(context.Connection.RemoteIpAddress),
                    _ => Window(limits, limits.EnrollmentPerClient));
            });
            AddPerAgentPolicy(options, AgentRateLimitOptions.Policies.Heartbeat, limits => limits.HeartbeatPerAgent);
            AddPerAgentPolicy(options, AgentRateLimitOptions.Policies.Poll, limits => limits.PollPerAgent);
            options.AddPolicy(AgentRateLimitOptions.Policies.FolderListing, context =>
            {
                var limits = context.RequestServices.GetRequiredService<AgentRateLimitOptions>();
                return RateLimitPartition.GetSlidingWindowLimiter(ResolvedTenantKey(context), _ => Window(limits, limits.FolderListingPerTenant));
            });
            AddPerAgentPolicy(options, AgentRateLimitOptions.Policies.Discovery, limits => limits.DiscoveryPerAgent);
            options.AddPolicy(AgentRateLimitOptions.Policies.Browse, context =>
            {
                var limits = context.RequestServices.GetRequiredService<AgentRateLimitOptions>();
                var tenant = ResolvedTenantKey(context);
                var user = context.User.Identity?.IsAuthenticated == true ? context.User.Claims.FirstOrDefault(c => c.Type == System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "anon" : "anon";
                return RateLimitPartition.GetSlidingWindowLimiter($"browse:{tenant}:{user}",
                    _ => Window(limits, limits.BrowsePerUser));
            });
            options.AddPolicy(AgentRateLimitOptions.Policies.DownloadPrepare, context =>
            {
                var limits = context.RequestServices.GetRequiredService<AgentRateLimitOptions>();
                var tenant = ResolvedTenantKey(context);
                var user = context.User.Identity?.IsAuthenticated == true ? context.User.Claims.FirstOrDefault(c => c.Type == System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "anon" : "anon";
                return RateLimitPartition.GetSlidingWindowLimiter($"download-prepare:{tenant}:{user}",
                    _ => Window(limits, limits.DownloadPreparePerUser));
            });
            AddPerTenantAgentPolicy(options, AgentRateLimitOptions.Policies.CreateDirectory, limits => limits.DiscoveryPerAgent);
            AddPerAgentPolicy(options, AgentRateLimitOptions.Policies.Connect, limits => limits.ConnectPerAgent);
            options.AddPolicy(AgentRateLimitOptions.Policies.PasskeyLoginOptions, context =>
            {
                var limits = context.RequestServices.GetRequiredService<AgentRateLimitOptions>();
                return RateLimitPartition.GetSlidingWindowLimiter(AgentClientKey.From(context.Connection.RemoteIpAddress),
                    _ => Window(limits, limits.PasskeyLoginOptionsPerClient));
            });
            options.AddPolicy(AgentRateLimitOptions.Policies.DemoRequests, context =>
            {
                var limits = context.RequestServices.GetRequiredService<AgentRateLimitOptions>();
                return RateLimitPartition.GetSlidingWindowLimiter(AgentClientKey.From(context.Connection.RemoteIpAddress),
                    _ => Window(limits, limits.DemoRequestsPerClient));
            });
            AddSetupPolicy(options, AgentRateLimitOptions.Policies.SetupStatus, limits => limits.SetupStatusPerClient);
            AddSetupPolicy(options, AgentRateLimitOptions.Policies.SetupStart, limits => limits.SetupStartPerClient);
            AddSetupPolicy(options, AgentRateLimitOptions.Policies.SetupFinish, limits => limits.SetupFinishPerClient);
            options.AddPolicy(AgentRateLimitOptions.Policies.DeletionCheck, context =>
            {
                var limits = context.RequestServices.GetRequiredService<AgentRateLimitOptions>();
                return RateLimitPartition.GetConcurrencyLimiter(ResolvedTenantKey(context),
                    _ => new ConcurrencyLimiterOptions
                    {
                        PermitLimit = limits.ParallelDeletionChecksPerTenant,
                        QueueLimit = limits.ParallelDeletionChecksPerTenant * 4,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst
                    });
            });
            options.OnRejected = async (context, cancellationToken) =>
            {
                var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var value) ? value : TimeSpan.FromSeconds(1);
                await WriteRateLimitedAsync(context.HttpContext, retryAfter, cancellationToken);
            };
        });
        return services;
    }

    public static async Task WriteRateLimitedAsync(HttpContext context, TimeSpan retryAfter, CancellationToken cancellationToken)
    {
        var seconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await context.Response.WriteAsJsonAsync(new AgentApiError
        {
            Error = AgentErrorCodes.RateLimited,
            Action = AgentErrorActions.RetryLater,
            RetryAfterSeconds = seconds
        }, cancellationToken);
    }

    private static string ResolvedTenantKey(HttpContext context)
    {
        var resolved = context.RequestServices.GetService<BackupPlatform.Application.Tenancy.ITenantContext>()?.TenantId;
        if (resolved is not null) return resolved.Value.ToString("N");
        return Guid.TryParse(context.Request.RouteValues["tenantId"]?.ToString(), out var parsed) ? parsed.ToString("N") : string.Empty;
    }

    private static void AddSetupPolicy(RateLimiterOptions options, string name, Func<AgentRateLimitOptions, int> permits) =>
        options.AddPolicy(name, context =>
        {
            var limits = context.RequestServices.GetRequiredService<AgentRateLimitOptions>();
            return RateLimitPartition.GetSlidingWindowLimiter(AgentClientKey.From(context.Connection.RemoteIpAddress), _ => Window(limits, permits(limits)));
        });

    private static void AddPerAgentPolicy(RateLimiterOptions options, string name, Func<AgentRateLimitOptions, int> permits) =>
        options.AddPolicy(name, context =>
        {
            var limits = context.RequestServices.GetRequiredService<AgentRateLimitOptions>();
            var key = AgentAuthentication.TryGetIdentity(context.User) is { } identity
                ? "agent:" + identity.AgentId.Value.ToString("N")
                : "client:" + AgentClientKey.From(context.Connection.RemoteIpAddress);
            return RateLimitPartition.GetSlidingWindowLimiter(key, _ => Window(limits, permits(limits)));
        });

    private static void AddPerTenantAgentPolicy(RateLimiterOptions options, string name, Func<AgentRateLimitOptions, int> permits) =>
        options.AddPolicy(name, context =>
        {
            var limits = context.RequestServices.GetRequiredService<AgentRateLimitOptions>();
            var key = (context.Request.RouteValues["tenantId"]?.ToString() ?? string.Empty) + ":"
                + (context.Request.RouteValues["agentId"]?.ToString() ?? string.Empty);
            return RateLimitPartition.GetSlidingWindowLimiter(key, _ => Window(limits, permits(limits)));
        });

    private static SlidingWindowRateLimiterOptions Window(AgentRateLimitOptions limits, int permits) => new()
    {
        PermitLimit = permits,
        Window = limits.Window,
        SegmentsPerWindow = 4,
        QueueLimit = 0,
        AutoReplenishment = true
    };
}
