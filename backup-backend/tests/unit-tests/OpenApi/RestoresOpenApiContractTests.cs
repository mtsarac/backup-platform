namespace BackupPlatform.UnitTests.OpenApi;

public sealed class RestoresOpenApiContractTests
{
    public static TheoryData<string, string, string> FrontendRestoresOperations => new()
    {
        { "/api/tenants/{tenantId}/restores", "get", "200" },
        { "/api/tenants/{tenantId}/restores/{restoreId}", "get", "200" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}/restore", "post", "202" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}/restore-precheck", "post", "202" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}/restore-verifications", "post", "202" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}/restore-discovery", "post", "202" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}/restore-targets", "get", "200" },
        { "/api/tenants/{tenantId}/restores/{restoreId}/cancel", "post", "200" },
        { "/api/tenants/{tenantId}/restores/{restoreId}/cleanup/retry", "post", "202" },
        { "/api/tenants/{tenantId}/backup-jobs/{jobId}/restores", "post", "202" },
        { "/api/tenants/{tenantId}/restores/{restoreId}/rollback-removal", "post", "202" },
        { "/api/tenants/{tenantId}/agents/{agentId}/database-logins", "post", "200" },
    };

    [Theory]
    [MemberData(nameof(FrontendRestoresOperations))]
    public void Operations_the_frontend_calls_declare_a_typed_json_response(string path, string method, string status) =>
        OpenApiContract.AssertTypedJsonResponse(path, method, status);
}
