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

    [Theory]
    [InlineData("put")]
    [InlineData("delete")]
    public void The_unknown_transport_secret_route_documents_its_400(string method) =>
        OpenApiContract.AssertDeclaresResponse("/api/platform/notification-transports/{key}/secret", method, "400");

    [Fact]
    public void The_sms_transport_update_is_documented_with_its_request_and_response() =>
        OpenApiContract.AssertRequestSchemaDeclared("/api/platform/notification-transports/sms", "put", "SmsTransportRequest");
}
