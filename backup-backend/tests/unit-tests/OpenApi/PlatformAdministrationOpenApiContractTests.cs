namespace BackupPlatform.UnitTests.OpenApi;

public sealed class PlatformAdministrationOpenApiContractTests
{
    public static TheoryData<string, string, string> FrontendOperations => new()
    {
        { "/api/platform/summary", "get", "200" },
        { "/api/platform/system-status", "get", "200" },
        { "/api/platform/tenants", "get", "200" },
        { "/api/platform/tenants", "post", "201" },
        { "/api/platform/tenants/{tenantId}", "get", "200" },
        { "/api/platform/tenants/{tenantId}", "put", "200" },
        { "/api/platform/tenants/{tenantId}/deletion", "get", "200" },
        { "/api/platform/tenants/{tenantId}/deletion", "post", "202" },
        { "/api/platform/tenants/{tenantId}/deletion/complete", "post", "200" },
        { "/api/platform/tenants/{tenantId}/deletion/force-finish", "post", "200" },
        { "/api/platform/tenants/{tenantId}/memberships", "get", "200" },
        { "/api/platform/tenants/{tenantId}/memberships", "post", "201" },
        { "/api/platform/agents", "get", "200" },
        { "/api/platform/tenants/{tenantId}/agents/{agentId}", "get", "200" },
        { "/api/platform/users", "get", "200" },
        { "/api/platform/users", "post", "201" },
        { "/api/platform/users/{userId}", "put", "200" },
        { "/api/platform/users/{userId}/disable", "post", "200" },
        { "/api/platform/users/{userId}/enable", "post", "200" },
        { "/api/platform/users/{userId}/temporary-password", "post", "200" },
        { "/api/platform/audit", "get", "200" },
    };

    [Theory]
    [MemberData(nameof(FrontendOperations))]
    public void Operations_the_frontend_calls_declare_a_typed_json_response(string path, string method, string status) =>
        OpenApiContract.AssertTypedJsonResponse(path, method, status);
}
