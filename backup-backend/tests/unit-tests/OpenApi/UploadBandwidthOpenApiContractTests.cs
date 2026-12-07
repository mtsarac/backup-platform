namespace BackupPlatform.UnitTests.OpenApi;

public sealed class UploadBandwidthOpenApiContractTests
{
    public static TheoryData<string, string, string> FrontendOperations => new()
    {
        { "/api/tenants/{tenantId}/upload-bandwidth", "get", "200" },
        { "/api/tenants/{tenantId}/upload-bandwidth/tenant", "put", "200" },
        { "/api/tenants/{tenantId}/upload-bandwidth/agents/{agentId}", "put", "200" },
        { "/api/tenants/{tenantId}/upload-bandwidth/jobs/{jobId}", "put", "200" },
        { "/api/tenants/{tenantId}/upload-bandwidth/tenant/profile", "put", "200" },
        { "/api/tenants/{tenantId}/upload-bandwidth/agents/{agentId}/profile", "put", "200" },
        { "/api/tenants/{tenantId}/upload-bandwidth/jobs/{jobId}/profile", "put", "200" },
        { "/api/tenants/{tenantId}/bandwidth-profiles", "get", "200" },
        { "/api/tenants/{tenantId}/bandwidth-profiles", "post", "200" },
        { "/api/tenants/{tenantId}/bandwidth-profiles/{profileId}", "put", "200" },
    };

    [Theory]
    [MemberData(nameof(FrontendOperations))]
    public void Operations_the_frontend_calls_declare_a_typed_json_response(string path, string method, string status) =>
        OpenApiContract.AssertTypedJsonResponse(path, method, status);
}
