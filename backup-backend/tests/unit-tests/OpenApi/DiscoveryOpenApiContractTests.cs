namespace BackupPlatform.UnitTests.OpenApi;

public sealed class DiscoveryOpenApiContractTests
{
    public static TheoryData<string, string, string> FrontendOperations => new()
    {
        { "/api/tenants/{tenantId}/discovery/agents", "get", "200" },
        { "/api/tenants/{tenantId}/discovery/instances", "get", "200" },
        { "/api/tenants/{tenantId}/discovery/instances/{instanceId}", "get", "200" },
        { "/api/tenants/{tenantId}/discovery/agents/{agentId}/rescan", "post", "202" },
        { "/api/tenants/{tenantId}/discovery/instances/{instanceId}/verify", "post", "202" },
        { "/api/tenants/{tenantId}/discovery/instances/{instanceId}/credential", "put", "200" },
    };

    [Theory]
    [MemberData(nameof(FrontendOperations))]
    public void Operations_the_frontend_calls_declare_a_typed_json_response(string path, string method, string status) =>
        OpenApiContract.AssertTypedJsonResponse(path, method, status);
}
