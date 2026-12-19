using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.S3;

namespace BackupPlatform.UnitTests.Storage;

public sealed class S3PresignerTests
{
    private static readonly S3StorageOptions Options = new(new Uri("https://s3.example.test"), "backup-bucket", "eu-central-1",
        Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Parse("22222222-2222-2222-2222-222222222222"));
    private static readonly S3Credential Credential = new("access-key", "secret-key");
    private static readonly StorageObjectKey Key = new("tenants/abc/jobs/def/artifact.bak");
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Presigns_a_put_with_the_exact_object_path_and_a_bounded_expiry()
    {
        var uri = S3Presigner.Presign(Options, Credential, HttpMethod.Put, Key,
            new Dictionary<string, string> { ["partNumber"] = "3", ["uploadId"] = "upload-id" }, Now.AddMinutes(10), Now);

        Assert.Equal("s3.example.test", uri.Host);
        Assert.Equal(S3ObjectPath.Build(Options, Key), uri.AbsolutePath);
        var query = Query(uri);
        Assert.Equal("AWS4-HMAC-SHA256", query["X-Amz-Algorithm"]);
        Assert.Equal("access-key/20261219/eu-central-1/s3/aws4_request", query["X-Amz-Credential"]);
        Assert.Equal("20261219T120000Z", query["X-Amz-Date"]);
        Assert.Equal("600", query["X-Amz-Expires"]);
        Assert.Equal("host", query["X-Amz-SignedHeaders"]);
        Assert.Equal("3", query["partNumber"]);
        Assert.Equal("upload-id", query["uploadId"]);
        Assert.Matches("^[0-9a-f]{64}$", query["X-Amz-Signature"]!);
        Assert.False(query.ContainsKey("X-Amz-Security-Token"));
    }

    [Fact]
    public void Presigns_a_create_with_the_uploads_parameter_and_session_token()
    {
        var uri = S3Presigner.Presign(Options, Credential with { SessionToken = "session" }, HttpMethod.Post, Key,
            new Dictionary<string, string> { ["uploads"] = "" }, Now.AddMinutes(5), Now);

        var query = Query(uri);
        Assert.Equal("session", query["X-Amz-Security-Token"]);
        Assert.True(uri.Query.Contains("uploads=", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(8)]
    public void Refuses_a_lifetime_outside_the_presign_window(int days)
    {
        Assert.Throws<StorageException>(() => S3Presigner.Presign(Options, Credential, HttpMethod.Get, Key, null,
            Now.AddDays(days), Now));
    }

    [Fact]
    public void Refuses_missing_credentials()
    {
        Assert.Throws<StorageException>(() => S3Presigner.Presign(Options, new S3Credential("", ""), HttpMethod.Get, Key, null,
            Now.AddMinutes(5), Now));
    }

    [Fact]
    public void The_same_inputs_produce_the_same_signature()
    {
        var first = S3Presigner.Presign(Options, Credential, HttpMethod.Head, Key, null, Now.AddMinutes(10), Now);
        var second = S3Presigner.Presign(Options, Credential, HttpMethod.Head, Key, null, Now.AddMinutes(10), Now);

        Assert.Equal(first, second);
    }

    private static Dictionary<string, string> Query(Uri uri) =>
        uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => pair.Length > 1 ? Uri.UnescapeDataString(pair[1]) : "");
}
