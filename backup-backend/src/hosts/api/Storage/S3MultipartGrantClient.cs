using System.Globalization;
using System.Text;
using System.Xml.Linq;
using BackupPlatform.Domain.Storage;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.S3;

namespace BackupPlatform.Api.Storage;

internal sealed class S3MultipartGrantClient(IHttpClientFactory clients)
{
    private HttpClient Http => clients.CreateClient("network-storage");

    public async Task<string> CreateAsync(StorageConnection connection, S3Credential credential, StorageObjectKey key,
        DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        var uri = Presign(connection, credential, HttpMethod.Post, key, UploadsQuery(), expiresAt);
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Post, uri) { Content = new ByteArrayContent([]) }, cancellationToken);
        var document = await ReadXmlAsync(response, cancellationToken);
        return document.Descendants().FirstOrDefault(x => x.Name.LocalName == "UploadId")?.Value
            ?? throw new StorageException(StorageFailureKind.Io, "S3 did not return a multipart upload identifier.");
    }

    public async Task<IReadOnlyList<(int Number, string ETag)>> ListPartsAsync(StorageConnection connection, S3Credential credential,
        StorageObjectKey key, string uploadId, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        var parts = new List<(int, string)>();
        string? marker = null;
        do
        {
            var query = new Dictionary<string, string> { ["uploadId"] = uploadId };
            if (marker is not null) query["part-number-marker"] = marker;
            var uri = Presign(connection, credential, HttpMethod.Get, key, query, expiresAt);
            using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, uri), cancellationToken);
            var document = await ReadXmlAsync(response, cancellationToken);
            foreach (var part in document.Descendants().Where(x => x.Name.LocalName == "Part"))
            {
                var number = part.Elements().SingleOrDefault(x => x.Name.LocalName == "PartNumber")?.Value;
                var etag = part.Elements().SingleOrDefault(x => x.Name.LocalName == "ETag")?.Value;
                if (!int.TryParse(number, CultureInfo.InvariantCulture, out var parsed) || etag is null)
                    throw new StorageException(StorageFailureKind.Io, "S3 returned an invalid part listing.");
                parts.Add((parsed, etag));
            }
            var next = document.Descendants().SingleOrDefault(x => x.Name.LocalName == "IsTruncated")?.Value == "true"
                ? document.Descendants().SingleOrDefault(x => x.Name.LocalName == "NextPartNumberMarker")?.Value
                : null;
            if (next is not null && (!int.TryParse(next, CultureInfo.InvariantCulture, out var nextNumber)
                || nextNumber <= (marker is null ? 0 : int.Parse(marker, CultureInfo.InvariantCulture))))
                throw new StorageException(StorageFailureKind.Io, "S3 returned an invalid part listing.");
            marker = next;
        } while (marker is not null);
        return parts;
    }

    public async Task CompleteAsync(StorageConnection connection, S3Credential credential, StorageObjectKey key,
        string uploadId, XElement completedParts, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        var uri = Presign(connection, credential, HttpMethod.Post, key, new Dictionary<string, string> { ["uploadId"] = uploadId }, expiresAt);
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(completedParts.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "application/xml")
        };
        request.Headers.TryAddWithoutValidation("If-None-Match", "*");
        using var response = await SendAsync(request, cancellationToken);
        var document = await ReadXmlAsync(response, cancellationToken);
        if (document.Name.LocalName == "Error")
            throw new StorageException(StorageFailureKind.Io, "S3 could not complete the multipart upload.");
    }

    public async Task AbortAsync(StorageConnection connection, S3Credential credential, StorageObjectKey key, string uploadId,
        DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        var uri = Presign(connection, credential, HttpMethod.Delete, key, new Dictionary<string, string> { ["uploadId"] = uploadId }, expiresAt);
        try { using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Delete, uri), cancellationToken); }
        catch (StorageException error) when (error.Kind == StorageFailureKind.NotFound) { }
    }

    public async Task DeleteAsync(StorageConnection connection, S3Credential credential, StorageObjectKey key,
        DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        var uri = Presign(connection, credential, HttpMethod.Delete, key, null, expiresAt);
        try { using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Delete, uri), cancellationToken); }
        catch (StorageException error) when (error.Kind == StorageFailureKind.NotFound) { }
    }

    public async Task<(bool Exists, long Size, string? ETag, DateTimeOffset Modified)> HeadAsync(StorageConnection connection,
        S3Credential credential, StorageObjectKey key, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        var uri = Presign(connection, credential, HttpMethod.Head, key, null, expiresAt);
        using var request = new HttpRequestMessage(HttpMethod.Head, uri);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        HttpResponseMessage response;
        try { response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new StorageException(StorageFailureKind.Timeout, "The S3 storage did not answer in time."); }
        catch (HttpRequestException exception)
        { throw new StorageException(StorageFailureKind.NetworkUnavailable, "The S3 storage is unreachable.", exception); }
        using (response)
        {
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return (false, 0, null, default);
            if (!response.IsSuccessStatusCode) throw Failure(response.StatusCode);
            return (true, response.Content.Headers.ContentLength ?? 0, response.Headers.ETag?.ToString(),
                response.Content.Headers.LastModified ?? DateTimeOffset.MinValue);
        }
    }

    public Uri Presign(StorageConnection connection, S3Credential credential, HttpMethod method, StorageObjectKey? key,
        IReadOnlyDictionary<string, string>? query, DateTimeOffset expiresAt,
        IReadOnlyDictionary<string, string>? signedHeaders = null)
    {
        var now = DateTimeOffset.UtcNow;
        if (expiresAt <= now)
            throw new StorageException(StorageFailureKind.AccessDenied, "The storage grant has expired.");
        return S3Presigner.Presign(Options(connection), credential, method, key, query, expiresAt, now, signedHeaders);
    }

    private static S3StorageOptions Options(StorageConnection connection)
    {
        var config = connection.Configuration;
        return new S3StorageOptions(new Uri(config["endpoint"]), config["bucket"], config["region"], connection.TenantId.Value, connection.Id);
    }

    private static Dictionary<string, string> UploadsQuery() => new() { ["uploads"] = "" };

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        HttpResponseMessage response;
        try { response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new StorageException(StorageFailureKind.Timeout, "The S3 storage did not answer in time."); }
        catch (HttpRequestException exception)
        { throw new StorageException(StorageFailureKind.NetworkUnavailable, "The S3 storage is unreachable.", exception); }
        if (response.IsSuccessStatusCode) return response;
        var status = response.StatusCode;
        response.Dispose();
        throw Failure(status);
    }

    private static StorageException Failure(System.Net.HttpStatusCode status) => new(status switch
    {
        System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized => StorageFailureKind.AccessDenied,
        System.Net.HttpStatusCode.NotFound => StorageFailureKind.NotFound,
        System.Net.HttpStatusCode.Conflict or System.Net.HttpStatusCode.PreconditionFailed => StorageFailureKind.AlreadyExists,
        System.Net.HttpStatusCode.InternalServerError or System.Net.HttpStatusCode.BadGateway
            or System.Net.HttpStatusCode.ServiceUnavailable or System.Net.HttpStatusCode.GatewayTimeout
            or System.Net.HttpStatusCode.TooManyRequests => StorageFailureKind.NetworkUnavailable,
        _ => StorageFailureKind.Io
    }, "The S3 storage rejected the operation.");

    private static async Task<XElement> ReadXmlAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await XElement.LoadAsync(stream, LoadOptions.None, cancellationToken);
        }
        catch (System.Xml.XmlException exception)
        {
            throw new StorageException(StorageFailureKind.Io, "S3 returned invalid metadata.", exception);
        }
    }
}
