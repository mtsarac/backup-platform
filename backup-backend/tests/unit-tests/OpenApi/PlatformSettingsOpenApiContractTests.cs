namespace BackupPlatform.UnitTests.OpenApi;

public sealed class PlatformSettingsOpenApiContractTests
{
    public static TheoryData<string, string, string> FrontendOperations => new()
    {
        { "/api/platform/tenants/{tenantId}/agent-enrollment", "get", "200" },
        { "/api/platform/tenants/{tenantId}/agent-enrollment", "put", "200" },
        { "/api/platform/agent-settings", "get", "200" },
        { "/api/platform/agent-settings", "put", "200" },
        { "/api/platform/encryption/status", "get", "200" },
        { "/api/platform/tenants/{tenantId}/wrap-keys", "get", "200" },
        { "/api/platform/tenants/{tenantId}/wrap-keys/rotate", "post", "201" },
        { "/api/platform/tenants/{tenantId}/wrap-keys/{version}/retire", "post", "200" },
        { "/api/demo-requests", "get", "200" },
        { "/api/demo-requests/notification-preference", "get", "200" },
        { "/api/demo-requests/notification-preference", "put", "200" },
    };

    [Theory]
    [MemberData(nameof(FrontendOperations))]
    public void Operations_the_frontend_calls_declare_a_typed_json_response(string path, string method, string status) =>
        OpenApiContract.AssertTypedJsonResponse(path, method, status);
}
