namespace BackupPlatform.UnitTests.OpenApi;

public sealed class PlatformPlansOpenApiContractTests
{
    public static TheoryData<string, string, string> FrontendOperations => new()
    {
        { "/api/platform/plans", "get", "200" },
        { "/api/platform/plans", "post", "201" },
        { "/api/platform/plans/{planId}", "put", "200" },
        { "/api/platform/plans/{planId}/enabled", "put", "200" },
        { "/api/platform/tenants/{tenantId}/subscription", "get", "200" },
        { "/api/platform/tenants/{tenantId}/subscription", "put", "200" },
        { "/api/platform/tenants/{tenantId}/subscription", "delete", "200" },
        { "/api/platform/tenants/{tenantId}/subscriptions", "get", "200" },
        { "/api/platform/tenants/{tenantId}/subscription/suspend", "post", "200" },
        { "/api/platform/tenants/{tenantId}/subscription/resume", "post", "200" },
        { "/api/platform/tenants/{tenantId}/subscription/storage-limit-override", "put", "200" },
    };

    [Theory]
    [MemberData(nameof(FrontendOperations))]
    public void Operations_the_frontend_calls_declare_a_typed_json_response(string path, string method, string status) =>
        OpenApiContract.AssertTypedJsonResponse(path, method, status);
}
