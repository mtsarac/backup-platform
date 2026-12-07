namespace BackupPlatform.UnitTests.OpenApi;

public sealed class ArtifactEncryptionOpenApiContractTests
{
    public static TheoryData<string, string, string> FrontendOperations => new()
    {
        { "/api/tenants/{tenantId}/encryption", "get", "200" },
        { "/api/tenants/{tenantId}/encryption/recovery-key", "put", "200" },
    };

    [Theory]
    [MemberData(nameof(FrontendOperations))]
    public void Operations_the_frontend_calls_declare_a_typed_json_response(string path, string method, string status) =>
        OpenApiContract.AssertTypedJsonResponse(path, method, status);
}
