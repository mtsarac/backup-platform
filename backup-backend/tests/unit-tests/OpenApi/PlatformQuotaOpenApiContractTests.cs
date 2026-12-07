namespace BackupPlatform.UnitTests.OpenApi;

public sealed class PlatformQuotaOpenApiContractTests
{
    public static TheoryData<string, string, string> FrontendOperations => new()
    {
        { "/api/platform/quota-policies", "get", "200" },
        { "/api/platform/quota-policies", "post", "201" },
        { "/api/platform/quota-policies/{policyId}", "put", "200" },
        { "/api/platform/storage-usage", "get", "200" },
        { "/api/platform/tenants/{tenantId}/storage-usage", "get", "200" },
        { "/api/platform/tenants/{tenantId}/quota", "get", "200" },
        { "/api/platform/tenants/{tenantId}/storage-usage/reconcile", "post", "200" },
        { "/api/platform/tenants/{tenantId}/storage-usage/rebuild", "post", "200" },
    };

    [Theory]
    [MemberData(nameof(FrontendOperations))]
    public void Operations_the_frontend_calls_declare_a_typed_json_response(string path, string method, string status) =>
        OpenApiContract.AssertTypedJsonResponse(path, method, status);
}
