using System.Text.Json;

namespace BackupPlatform.UnitTests.OpenApi;

public sealed class JobVersionOpenApiContractTests
{
    public static TheoryData<string, string> VersionedOperations => new()
    {
        { "/api/tenants/{tenantId}/backup-jobs/{jobId}", "put" },
        { "/api/tenants/{tenantId}/backup-jobs/{jobId}/plan", "put" },
        { "/api/tenants/{tenantId}/backup-jobs/{jobId}/retention", "put" },
        { "/api/tenants/{tenantId}/upload-bandwidth/jobs/{jobId}", "put" },
        { "/api/tenants/{tenantId}/upload-bandwidth/jobs/{jobId}/profile", "put" },
        { "/api/platform/notification-transports/email", "put" },
        { "/api/platform/notification-transports/sms", "put" },
        { "/api/platform/notification-transports/webhook", "put" },
    };

    [Theory]
    [MemberData(nameof(VersionedOperations))]
    public void Versioned_puts_declare_missing_and_stale_version_responses(string path, string method)
    {
        OpenApiContract.AssertDeclaresResponse(path, method, "400");
        OpenApiContract.AssertDeclaresResponse(path, method, "409");
        OpenApiContract.AssertRequestSchemaDeclared(path, method, SchemaOf(path));
    }

    [Theory]
    [InlineData("BackupJobView")]
    [InlineData("EmailTransportResponse")]
    [InlineData("SmsTransportResponse")]
    [InlineData("WebhookTransportResponse")]
    public void Version_answers_declare_version(string schema)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(OpenApiPath()));
        Assert.True(document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(schema)
            .GetProperty("properties").TryGetProperty("version", out _), $"{schema} does not declare version");
    }

    private static string SchemaOf(string path) => path switch
    {
        var p when p.EndsWith("/backup-jobs/{jobId}", StringComparison.Ordinal) => "UpdateBackupJobRequest",
        var p when p.EndsWith("/plan", StringComparison.Ordinal) => "BackupPlanRequest",
        var p when p.EndsWith("/retention", StringComparison.Ordinal) => "BackupRetentionPolicyRequest",
        var p when p.EndsWith("/profile", StringComparison.Ordinal) => "BandwidthProfileAssignmentRequest",
        var p when p.EndsWith("/jobs/{jobId}", StringComparison.Ordinal) => "UploadBandwidthLimitRequest",
        var p when p.EndsWith("/webhook", StringComparison.Ordinal) => "WebhookTransportRequest",
        var p when p.EndsWith("/email", StringComparison.Ordinal) => "EmailTransportRequest",
        _ => "SmsTransportRequest"
    };

    private static string OpenApiPath()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "openapi", "BackupPlatform.Api.json");
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("openapi/BackupPlatform.Api.json was not found above " + AppContext.BaseDirectory);
    }
}
