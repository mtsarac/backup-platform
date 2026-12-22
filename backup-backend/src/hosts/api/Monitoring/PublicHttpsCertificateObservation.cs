using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace BackupPlatform.Api.Monitoring;

public static class PublicHttpsCertificateStates
{
    public const string Valid = "valid";
    public const string Expiring = "expiring";
    public const string Expired = "expired";
    public const string Unreachable = "unreachable";
    public const string Unknown = "unknown";
}

public interface IPublicHttpsCertificateObserver
{
    Task<SystemStatusCertificate> ObserveAsync(CancellationToken cancellationToken);
}

public sealed class PublicHttpsCertificateObserver(MonitoringOptions options, TimeProvider time) : IPublicHttpsCertificateObserver
{
    public const string Source = "public_https";
    public const string TimeoutDetail = "timeout";
    public const string ConnectionFailedDetail = "connection_failed";
    public const string ValidationFailedDetail = "tls_validation_failed";
    public const string ExpiredDetail = "certificate_expired";
    public const string ExpiryUnreadableDetail = "expiry_unreadable";

    public static string Classify(bool received, DateTimeOffset? expiresAt, bool validated, DateTimeOffset now, TimeSpan warningWindow)
    {
        if (!received) return PublicHttpsCertificateStates.Unreachable;
        if (expiresAt is null) return PublicHttpsCertificateStates.Unknown;
        if (expiresAt <= now) return PublicHttpsCertificateStates.Expired;
        if (!validated) return PublicHttpsCertificateStates.Unreachable;
        return expiresAt - now <= warningWindow ? PublicHttpsCertificateStates.Expiring : PublicHttpsCertificateStates.Valid;
    }

    public async Task<SystemStatusCertificate> ObserveAsync(CancellationToken cancellationToken)
    {
        var endpoint = options.PublicHttps.EndpointUri
            ?? throw new InvalidOperationException("Monitoring:PublicHttps:Endpoint is not configured.");
        var now = time.GetUtcNow();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.PublicHttpsTimeout);
        var received = false;
        DateTimeOffset? expiresAt = null;
        var validated = false;
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(endpoint.Host, endpoint.Port, timeout.Token);
            await using var tls = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
            var authentication = new SslClientAuthenticationOptions
            {
                TargetHost = endpoint.Host,
                RemoteCertificateValidationCallback = (_, remote, _, errors) =>
                {
                    received = remote is not null;
                    expiresAt = ReadExpiry(remote);
                    return errors == SslPolicyErrors.None;
                }
            };
            await tls.AuthenticateAsClientAsync(authentication, timeout.Token);
            validated = true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Entry(now, endpoint, PublicHttpsCertificateStates.Unreachable, null, TimeoutDetail);
        }
        catch (Exception exception) when (exception is SocketException or IOException or AuthenticationException)
        {
            var failureState = Classify(received, expiresAt, validated, now, options.PublicHttpsWarning);
            var detail = failureState switch
            {
                PublicHttpsCertificateStates.Expired => ExpiredDetail,
                PublicHttpsCertificateStates.Unknown => ExpiryUnreadableDetail,
                PublicHttpsCertificateStates.Unreachable => received ? ValidationFailedDetail : ConnectionFailedDetail,
                _ => null
            };
            return Entry(now, endpoint, failureState, expiresAt, detail);
        }
        var state = Classify(received, expiresAt, validated, now, options.PublicHttpsWarning);
        return Entry(now, endpoint, state, expiresAt, state == PublicHttpsCertificateStates.Unknown ? ExpiryUnreadableDetail : null);
    }

    private SystemStatusCertificate Entry(DateTimeOffset now, Uri endpoint, string state, DateTimeOffset? expiresAt, string? detail) =>
        new(Source, state, endpoint.Host, expiresAt,
            expiresAt is null ? null : (int)Math.Floor((expiresAt.Value - now).TotalDays),
            options.PublicHttps.WarningDays, detail);

    private static DateTimeOffset? ReadExpiry(X509Certificate? certificate)
    {
        if (certificate is null) return null;
        try
        {
            using var loaded = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
            return new DateTimeOffset(loaded.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or ArgumentException)
        {
            return null;
        }
    }
}
