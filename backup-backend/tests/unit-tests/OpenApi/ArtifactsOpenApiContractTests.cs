namespace BackupPlatform.UnitTests.OpenApi;

public sealed class ArtifactsOpenApiContractTests
{
    public static TheoryData<string, string, string> FrontendArtifactsOperations => new()
    {
        { "/api/tenants/{tenantId}/backup-artifacts", "get", "200" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}", "get", "200" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}", "delete", "202" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}/cancel-delete", "post", "200" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}/replicas/{replicaId}/retry-delete", "post", "200" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}/replicas/{replicaId}/abandon-delete", "post", "200" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}/repairs", "post", "202" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}/repairs", "get", "200" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}/repairs/{repairId}", "get", "200" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}/repairs/{repairId}/cancel", "post", "200" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}/download-availability", "get", "200" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}/downloads", "post", "200" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}/downloads/{sessionId}", "get", "200" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}/downloads/{sessionId}/content", "get", "200" },
        { "/api/tenants/{tenantId}/backup-artifacts/{artifactId}/downloads/{sessionId}/content", "post", "200" },
    };

    [Theory]
    [MemberData(nameof(FrontendArtifactsOperations))]
    public void Operations_the_frontend_calls_declare_a_typed_json_response(string path, string method, string status) =>
        OpenApiContract.AssertTypedJsonResponse(path, method, status);
}
