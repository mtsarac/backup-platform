namespace BackupPlatform.UnitTests.OpenApi;

public sealed class BackupsOpenApiContractTests
{
    public static TheoryData<string, string, string> FrontendOperations => new()
    {
        { "/api/tenants/{tenantId}/dashboard", "get", "200" },
        { "/api/tenants/{tenantId}/backup-jobs/{jobId}/restore-points", "get", "200" },
        { "/api/tenants/{tenantId}/backup-jobs/{jobId}/restore-precheck", "post", "200" },
        { "/api/tenants/{tenantId}/backup-jobs", "get", "200" },
        { "/api/tenants/{tenantId}/backup-jobs", "post", "201" },
        { "/api/tenants/{tenantId}/backup-jobs/{jobId}", "get", "200" },
        { "/api/tenants/{tenantId}/backup-jobs/{jobId}", "put", "200" },
        { "/api/tenants/{tenantId}/backup-jobs/health-timeline", "get", "200" },
        { "/api/tenants/{tenantId}/backup-jobs/{jobId}/health", "get", "200" },
        { "/api/tenants/{tenantId}/observability/health-summary", "get", "200" },
        { "/api/tenants/{tenantId}/backup-jobs/{jobId}/schedule/occurrences", "get", "200" },
        { "/api/tenants/{tenantId}/backup-jobs/{jobId}/enable", "post", "200" },
        { "/api/tenants/{tenantId}/backup-jobs/{jobId}/disable", "post", "200" },
        { "/api/tenants/{tenantId}/backup-jobs/{jobId}/runs", "post", "200" },
        { "/api/tenants/{tenantId}/backup-runs", "get", "200" },
        { "/api/tenants/{tenantId}/backup-runs/{runId}", "get", "200" },
        { "/api/tenants/{tenantId}/backup-runs/{runId}/retry", "post", "200" },
        { "/api/tenants/{tenantId}/backup-runs/{runId}/cancel", "post", "200" },
    };

    [Theory]
    [MemberData(nameof(FrontendOperations))]
    public void Operations_the_frontend_calls_declare_a_typed_json_response(string path, string method, string status) =>
        OpenApiContract.AssertTypedJsonResponse(path, method, status);
}
