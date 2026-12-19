namespace BackupPlatform.Api.Health;

public sealed record HealthCheckResult(string Code, string Outcome);

public sealed record HealthResponse(string Status, IReadOnlyList<HealthCheckResult> Checks);

public static class HealthEndpoints
{
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/health/live", () => Results.Ok(new HealthResponse("ok", [new HealthCheckResult("process", "pass")]))).AllowAnonymous();
        endpoints.MapGet("/health/ready", async (ReadinessProbe probe, CancellationToken cancellationToken) =>
        {
            var checks = await probe.RunAsync(cancellationToken);
            var healthy = checks.All(check => check.Outcome == "pass");
            return Results.Json(
                new HealthResponse(healthy ? "ok" : "degraded", checks),
                statusCode: healthy ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
        }).AllowAnonymous();
        return endpoints;
    }
}
