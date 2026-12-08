namespace BackupPlatform.UnitTests.OpenApi;

public sealed class PlatformNotificationsOpenApiContractTests
{
    public static TheoryData<string, string, string> FrontendOperations => new()
    {
        { "/api/platform/notification-transports", "get", "200" },
        { "/api/platform/notification-transports/email", "put", "200" },
        { "/api/platform/notification-transports/email/secret", "put", "200" },
        { "/api/platform/notification-transports/email/secret", "delete", "200" },
        { "/api/platform/notification-transports/sms/secret", "put", "200" },
        { "/api/platform/notification-transports/sms/secret", "delete", "200" },
        { "/api/platform/notifications/deliveries/failed", "get", "200" },
        { "/api/platform/notifications/history-retention", "get", "200" },
        { "/api/platform/notifications/history-retention", "put", "200" },
    };

    [Theory]
    [MemberData(nameof(FrontendOperations))]
    public void Operations_the_frontend_calls_declare_a_typed_json_response(string path, string method, string status) =>
        OpenApiContract.AssertTypedJsonResponse(path, method, status);
}
