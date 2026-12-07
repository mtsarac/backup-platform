namespace BackupPlatform.UnitTests.OpenApi;

public sealed class SharesOpenApiContractTests
{
    public static TheoryData<string, string, string> FrontendSharesOperations => new()
    {
        { "/api/tenants/{tenantId}/backup-shares", "get", "200" },
        { "/api/tenants/{tenantId}/backup-shares/{shareId}", "get", "200" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}/shares", "post", "201" },
        { "/api/tenants/{tenantId}/backup-shares/{shareId}/extend", "post", "200" },
        { "/api/tenants/{tenantId}/backup-shares/{shareId}/revoke", "post", "200" },
        { "/api/tenants/{tenantId}/backup-shares/download-attempts", "get", "200" },
        { "/api/platform/backup-shares", "get", "200" },
        { "/api/platform/backup-shares/{shareId}", "get", "200" },
        { "/api/platform/backup-shares", "post", "201" },
        { "/api/platform/download-attempts", "get", "200" },
        { "/api/platform/settings/audit-retention", "get", "200" },
        { "/api/platform/settings/audit-retention", "put", "200" },
    };

    [Theory]
    [MemberData(nameof(FrontendSharesOperations))]
    public void Operations_the_frontend_calls_declare_a_typed_json_response(string path, string method, string status) =>
        OpenApiContract.AssertTypedJsonResponse(path, method, status);
}
