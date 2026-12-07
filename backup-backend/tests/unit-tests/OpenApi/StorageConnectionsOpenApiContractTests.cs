namespace BackupPlatform.UnitTests.OpenApi;

public sealed class StorageConnectionsOpenApiContractTests
{
    private const string Tenant = "/api/tenants/{tenantId}/storage-connections";
    private const string Platform = "/api/platform/storage-connections";
    private const string PlatformTenant = "/api/platform/tenants/{tenantId}/storage-connections";

    public static TheoryData<string, string, string> FrontendOperations => new()
    {
        { "/api/tenants/{tenantId}/storage-providers", "get", "200" },
        { Tenant, "get", "200" },
        { Tenant, "post", "201" },
        { Tenant + "/{id}", "put", "200" },
        { Tenant + "/{id}/secret", "put", "200" },
        { Tenant + "/{id}/secret", "delete", "200" },
        { Tenant + "/{id}/test", "post", "200" },
        { Tenant + "/{id}/enable", "post", "200" },
        { Tenant + "/{id}/disable", "post", "200" },
        { Tenant + "/{id}/capacity", "get", "200" },
        { Tenant + "/{id}/probe", "post", "200" },
        { Tenant + "/{id}/google-drive/authorize-url", "post", "200" },
        { Tenant + "/{id}/google-drive/disconnect", "post", "200" },
        { "/api/platform/storage-providers", "get", "200" },
        { Platform, "get", "200" },
        { PlatformTenant, "get", "200" },
        { PlatformTenant, "post", "201" },
        { Platform + "/{id}", "put", "200" },
        { Platform + "/{id}/secret", "put", "200" },
        { Platform + "/{id}/secret", "delete", "200" },
        { Platform + "/{id}/test", "post", "200" },
        { Platform + "/{id}/enable", "post", "200" },
        { Platform + "/{id}/disable", "post", "200" },
    };

    [Theory]
    [MemberData(nameof(FrontendOperations))]
    public void Operations_the_frontend_calls_declare_a_typed_json_response(string path, string method, string status) =>
        OpenApiContract.AssertTypedJsonResponse(path, method, status);
}
