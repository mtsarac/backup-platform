using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.StorageProviders.S3;

public static class S3Presigner
{
    public const string Algorithm = "AWS4-HMAC-SHA256";
    public const string SignedHeaders = "host";

    public static Uri Presign(S3StorageOptions options, S3Credential credential, HttpMethod method, StorageObjectKey? key,
        IReadOnlyDictionary<string, string>? query, DateTimeOffset expiresAt, DateTimeOffset now,
        IReadOnlyDictionary<string, string>? signedHeaders = null)
    {
        if (string.IsNullOrWhiteSpace(credential.AccessKey) || string.IsNullOrWhiteSpace(credential.SecretKey))
            throw new StorageException(StorageFailureKind.AuthenticationFailed, "The S3 credentials are unavailable.");
        var lifetime = expiresAt - now;
        if (lifetime <= TimeSpan.Zero || lifetime > TimeSpan.FromDays(7))
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "The S3 grant lifetime is invalid.");

        var timestamp = now.UtcDateTime.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);
        var date = now.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var scope = $"{date}/{options.Region}/s3/aws4_request";
        var headers = (signedHeaders ?? new Dictionary<string, string>()).Append(new("host", options.Endpoint.Authority))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var headerNames = string.Join(';', headers.Keys.Order(StringComparer.Ordinal));
        var parameters = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["X-Amz-Algorithm"] = Algorithm,
            ["X-Amz-Credential"] = $"{credential.AccessKey}/{scope}",
            ["X-Amz-Date"] = timestamp,
            ["X-Amz-Expires"] = ((long)lifetime.TotalSeconds).ToString(CultureInfo.InvariantCulture),
            ["X-Amz-SignedHeaders"] = headerNames
        };
        if (credential.SessionToken is { Length: > 0 } session) parameters["X-Amz-Security-Token"] = session;
        if (query is not null)
            foreach (var (name, value) in query) parameters[name] = value;

        var path = S3ObjectPath.Build(options, key);
        var canonicalQuery = string.Join('&', parameters.Select(p => $"{Escape(p.Key)}={Escape(p.Value)}"));
        var canonicalHeaders = string.Concat(headers.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{pair.Key}:{pair.Value.Trim()}\n"));
        var canonicalRequest = string.Join('\n', method.Method, path, canonicalQuery, canonicalHeaders, headerNames, "UNSIGNED-PAYLOAD");
        var stringToSign = string.Join('\n', Algorithm, timestamp, scope,
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest))));
        var signature = Convert.ToHexStringLower(Hmac(SigningKey(credential.SecretKey, date, options.Region), stringToSign));
        return new Uri(options.Endpoint.GetLeftPart(UriPartial.Authority) + path + "?" + canonicalQuery + "&X-Amz-Signature=" + signature);
    }

    private static byte[] SigningKey(string secret, string date, string region) =>
        Hmac(Hmac(Hmac(Hmac(Encoding.UTF8.GetBytes("AWS4" + secret), date), region), "s3"), "aws4_request");

    private static byte[] Hmac(byte[] key, string value) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(value));

    private static string Escape(string value) => Uri.EscapeDataString(value);
}

public static class S3ObjectPath
{
    public static string Build(S3StorageOptions options, StorageObjectKey? key) =>
        "/" + Uri.EscapeDataString(options.Bucket) + (key is null ? ""
            : $"/tenants/{options.TenantId:N}/connections/{options.ConnectionId:N}/" + string.Join('/', key.Value.Split('/').Select(Uri.EscapeDataString)));
}
