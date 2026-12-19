using System.Text.Json;
using BackupPlatform.Contracts.Backups;

namespace BackupPlatform.UnitTests.Storage;

public sealed class TaskStorageAccessContractTests
{
    [Fact]
    public void AccessResponseCarriesNoStorageCredentialFields()
    {
        var response = new TaskStorageAccessResponse
        {
            ProviderType = "s3",
            GetUrl = "https://s3.example.test/bucket/key?X-Amz-Signature=signature",
            HeadUrl = "https://s3.example.test/bucket/key?X-Amz-Signature=signature",
            ExpiresAt = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero)
        };

        var json = JsonSerializer.Serialize(response, JsonSerializerOptions.Web);

        Assert.DoesNotContain("\"accessKey\"", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"secretKey\"", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"sessionToken\"", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AccessResponseKeepsTheGoogleDriveTokenWithItsExpiry()
    {
        var expiresAt = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var response = new TaskStorageAccessResponse
        {
            ProviderType = "google-drive",
            AccessToken = "drive-token",
            ExpiresAt = expiresAt,
            FolderId = "folder"
        };

        using var document = JsonDocument.Parse(JsonSerializer.Serialize(response, JsonSerializerOptions.Web));

        Assert.Equal("drive-token", document.RootElement.GetProperty("accessToken").GetString());
        Assert.Equal(expiresAt, document.RootElement.GetProperty("expiresAt").GetDateTimeOffset());
    }
}
