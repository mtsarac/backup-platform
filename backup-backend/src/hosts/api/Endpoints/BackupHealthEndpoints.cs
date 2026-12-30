using BackupPlatform.Api.Security;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Tenancy;

namespace BackupPlatform.Api.Endpoints;

public static class BackupHealthEndpoints
{
    public static IEndpointRouteBuilder MapBackupHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var tenant = endpoints.MapTenantGroup();
        tenant.MapGet("/backup-jobs/{jobId:guid}/health", GetJobAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BackupJobHealth>();
        tenant.MapGet("/observability/health-summary", GetSummaryAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BackupHealthSummary>();
        return endpoints;
    }

    private static async Task<IResult> GetJobAsync(Guid jobId, ITenantContext tenant, BackupHealthEvaluator evaluator, CancellationToken cancellationToken)
    {
        var health = await evaluator.GetJobAsync(tenant.TenantId!, jobId, cancellationToken);
        return health is null ? Results.NotFound() : Results.Ok(health);
    }

    private static async Task<IResult> GetSummaryAsync(ITenantContext tenant, BackupHealthEvaluator evaluator, CancellationToken cancellationToken) =>
        Results.Ok(await evaluator.GetSummaryAsync(tenant.TenantId!, cancellationToken));
}
