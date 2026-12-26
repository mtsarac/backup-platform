namespace BackupPlatform.UnitTests.OpenApi;

public sealed class PlatformStorageAreasOpenApiContractTests
{
    public static TheoryData<string, string, string> FrontendOperations => new()
    {
        { "/api/platform/storage/areas", "get", "200" },
        { "/api/platform/storage/areas/mounted-folders", "get", "200" },
        { "/api/platform/storage/areas", "post", "201" },
        { "/api/platform/storage/areas/{areaId}", "get", "200" },
        { "/api/platform/storage/areas/{areaId}", "put", "200" },
        { "/api/platform/storage/areas/{areaId}/workspaces", "get", "200" }
    };

    [Theory]
    [MemberData(nameof(FrontendOperations))]
    public void Operations_the_frontend_calls_declare_a_typed_json_response(string path, string method, string status) =>
        OpenApiContract.AssertTypedJsonResponse(path, method, status);

    [Fact]
    public void Create_declares_its_request_schema() =>
        OpenApiContract.AssertRequestSchemaDeclared("/api/platform/storage/areas", "post", "StorageAreaRequest");

    [Fact]
    public void Update_declares_its_request_schema() =>
        OpenApiContract.AssertRequestSchemaDeclared("/api/platform/storage/areas/{areaId}", "put", "StorageAreaRequest");

    [Fact]
    public void Delete_declares_its_empty_response() =>
        OpenApiContract.AssertDeclaresResponse("/api/platform/storage/areas/{areaId}", "delete", "204");
}
