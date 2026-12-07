namespace BackupPlatform.UnitTests.OpenApi;

public sealed class NotificationsOpenApiContractTests
{
    public static TheoryData<string, string, string> FrontendNotificationsOperations => new()
    {
        { "/api/tenants/{tenantId}/notifications/policy", "get", "200" },
        { "/api/tenants/{tenantId}/notifications/policy", "put", "200" },
        { "/api/tenants/{tenantId}/notifications/channels", "get", "200" },
        { "/api/tenants/{tenantId}/notifications/channels", "post", "201" },
        { "/api/tenants/{tenantId}/notifications/channels/{id}", "put", "200" },
        { "/api/tenants/{tenantId}/notifications/channels/{id}/secret", "put", "200" },
        { "/api/tenants/{tenantId}/notifications/channels/{id}/secret", "delete", "200" },
        { "/api/tenants/{tenantId}/notifications/channels/{id}/enable", "post", "200" },
        { "/api/tenants/{tenantId}/notifications/channels/{id}/disable", "post", "200" },
        { "/api/tenants/{tenantId}/notifications/channels/{id}/test", "post", "202" },
        { "/api/tenants/{tenantId}/notifications/deliveries", "get", "200" },
        { "/api/notifications/in-app", "get", "200" },
    };

    [Theory]
    [MemberData(nameof(FrontendNotificationsOperations))]
    public void Operations_the_frontend_calls_declare_a_typed_json_response(string path, string method, string status) =>
        OpenApiContract.AssertTypedJsonResponse(path, method, status);
}
