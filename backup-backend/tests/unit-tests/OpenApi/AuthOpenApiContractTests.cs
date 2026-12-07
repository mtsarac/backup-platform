namespace BackupPlatform.UnitTests.OpenApi;

public sealed class AuthOpenApiContractTests
{
    public static TheoryData<string, string, string> FrontendOperations => new()
    {
        { "/api/auth/email-recovery", "get", "200" },
        { "/api/auth/login", "post", "200" },
        { "/api/auth/change-password", "post", "200" },
        { "/api/auth/antiforgery", "get", "200" },
        { "/api/auth/sessions", "get", "200" },
        { "/api/auth/security", "get", "200" },
        { "/api/auth/security/totp/setup", "post", "200" },
        { "/api/auth/security/totp/enroll", "post", "200" },
        { "/api/auth/security/recovery-codes/regenerate", "post", "200" },
        { "/api/auth/passkeys", "get", "200" },
        { "/api/auth/passkeys/register/options", "post", "200" },
        { "/api/auth/passkeys/register", "post", "201" },
        { "/api/auth/passkeys/login/options", "post", "200" },
        { "/api/auth/passkeys/second-factor/options", "post", "200" },
        { "/api/auth/session", "get", "200" },
        { "/api/me", "get", "200" },
        { "/api/me/tenants", "get", "200" },
        { "/api/demo-requests", "post", "201" },
    };

    [Theory]
    [MemberData(nameof(FrontendOperations))]
    public void Operations_the_frontend_calls_declare_a_typed_json_response(string path, string method, string status) =>
        OpenApiContract.AssertTypedJsonResponse(path, method, status);
}
