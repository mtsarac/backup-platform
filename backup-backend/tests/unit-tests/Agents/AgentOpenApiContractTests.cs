using BackupPlatform.UnitTests.OpenApi;

namespace BackupPlatform.UnitTests.Agents;

public sealed class AgentOpenApiContractTests
{
    public static TheoryData<string, string, string> FrontendAgentOperations => new()
    {
        { "/api/tenants/{tenantId}/agents", "get", "200" },
        { "/api/tenants/{tenantId}/agents/{agentId}", "get", "200" },
        { "/api/tenants/{tenantId}/agent-enrollment", "get", "200" },
        { "/api/tenants/{tenantId}/agent-enrollment", "put", "200" },
        { "/api/tenants/{tenantId}/agent-enrollment-tokens", "get", "200" },
        { "/api/tenants/{tenantId}/agent-enrollment-tokens", "post", "201" },
        { "/api/tenants/{tenantId}/agent-enrollment-tokens/{tokenId}", "get", "200" },
        { "/api/agent-dist/status", "get", "200" },
    };

    [Theory]
    [MemberData(nameof(FrontendAgentOperations))]
    public void Operations_the_frontend_calls_declare_a_typed_json_response(string path, string method, string status) =>
        OpenApiContract.AssertTypedJsonResponse(path, method, status);
}
