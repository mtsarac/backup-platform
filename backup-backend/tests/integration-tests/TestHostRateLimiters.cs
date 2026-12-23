using System.Reflection;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;

namespace BackupPlatform.IntegrationTests;

internal sealed class TestHostRateLimiters : IAsyncDisposable
{
    private const string Middleware = "Microsoft.AspNetCore.RateLimiting.RateLimitingMiddleware";
    private const string EndpointLimiter = "_endpointLimiter";
    private readonly List<RequestDelegate> _pipelines = [];

    public void Watch(RequestDelegate pipeline) => _pipelines.Add(pipeline);

    public async ValueTask DisposeAsync()
    {
        var found = _pipelines.Select(pipeline => RateLimitingMiddlewares(pipeline).ToArray()).ToArray();
        _pipelines.Clear();
        if (found.Any(middlewares => middlewares.Length == 0))
            throw new InvalidOperationException($"A test host pipeline has no {Middleware}; test hosts would stay in memory.");
        foreach (var middleware in found.SelectMany(middlewares => middlewares))
        {
            var field = middleware.GetType().GetField(EndpointLimiter, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException($"{Middleware} no longer has {EndpointLimiter}; test hosts would stay in memory.");
            await ((PartitionedRateLimiter<HttpContext>)field.GetValue(middleware)!).DisposeAsync();
        }
    }

    private static IEnumerable<object> RateLimitingMiddlewares(RequestDelegate pipeline)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<object>([pipeline]);
        while (pending.TryPop(out var current))
        {
            if (!seen.Add(current)) continue;
            if (current is Delegate step)
            {
                if (step.Target is { } owner) pending.Push(owner);
                continue;
            }
            var type = current.GetType();
            if (type.FullName == Middleware) yield return current;
            for (var level = type; level is not null; level = level.BaseType)
                foreach (var field in level.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (field.GetValue(current) is { } value && (value is Delegate || value.GetType().Name.EndsWith("Middleware", StringComparison.Ordinal)))
                        pending.Push(value);
        }
    }
}
