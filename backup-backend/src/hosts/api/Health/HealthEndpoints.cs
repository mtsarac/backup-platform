using System.Text.Json.Serialization;

namespace BackupPlatform.Api.Health;

public sealed record HealthCheckResult(
    string Code,
    string Outcome,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Codes = null);

public sealed record HealthResponse(string Status, IReadOnlyList<HealthCheckResult> Checks);

public static class HealthEndpoints
{
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/health/live", (HttpContext context) =>
        {
            context.Response.Headers["Cache-Control"] = "no-store";
            return Results.Ok(new HealthResponse("ok", [new HealthCheckResult("process", "pass")]));
        }).AllowAnonymous();
        endpoints.MapGet("/health/ready", async (HttpContext context, ReadinessProbe probe, CancellationToken cancellationToken) =>
        {
            context.Response.Headers["Cache-Control"] = "no-store";
            var checks = await probe.RunAsync(cancellationToken);
            var ready = checks.All(check => check.Outcome != StorageReadinessOutcome.Fail);
            var status = checks.All(check => check.Outcome == StorageReadinessOutcome.Pass) ? "ok" : "degraded";
            return Results.Json(
                new HealthResponse(status, checks),
                statusCode: ready ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
        }).AllowAnonymous();
        return endpoints;
    }
}
