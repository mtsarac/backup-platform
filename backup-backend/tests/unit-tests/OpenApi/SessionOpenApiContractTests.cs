namespace BackupPlatform.UnitTests.OpenApi;

public sealed class SessionOpenApiContractTests
{
    public static TheoryData<string, string, string> FrontendOperations => new()
    {
        { "/api/me", "get", "200" },
        { "/api/me/tenants", "get", "200" },
        { "/api/tenants/{tenantId}/context", "get", "200" },
        { "/api/auth/session", "get", "200" },
    };

    [Theory]
    [MemberData(nameof(FrontendOperations))]
    public void Operations_the_frontend_calls_declare_a_typed_json_response(string path, string method, string status) =>
        OpenApiContract.AssertTypedJsonResponse(path, method, status);
}
