using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Agent.Transport;
using BackupPlatform.Contracts.Agents;

namespace BackupPlatform.Agent.Host;

/// <summary>Enrolls or rotates a client key locally; only the CSR and public certificate cross the network.</summary>
public static class AgentCertificateCommand
{
    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        if (args.Length is < 2 or > 3 || args[1] is not ("enroll" or "rotate"))
        {
            Console.Error.WriteLine(AgentText.Get(AgentMessage.CertificateUsage));
            return 1;
        }
        try
        {
            var password = AgentMtlsPasswordFile.ResolveOrCreate();
            if (password.Length < 12) throw new InvalidOperationException(AgentText.Get(AgentMessage.CertificatePasswordRequired));
            var directory = AgentCredentialStoreFactory.ResolveDirectory(args.Length == 3 ? args[2] : null);
            using var lease = AgentEnrollmentLease.Acquire(directory);
            var store = AgentCredentialStoreFactory.Create(directory);
            var identity = await store.LoadAsync(cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException(AgentText.Get(AgentMessage.CertificateEnrollFirst));
            var configured = Environment.GetEnvironmentVariable("AGENT_MTLS_CERTIFICATE_PATH");
            using var currentCertificate = args[1] == "rotate" && configured is not null && File.Exists(configured) ? AgentMtlsTransport.LoadCertificate() : null;
            using var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
            if (currentCertificate is not null)
            {
                // A proxy that only requests a client certificate sends no acceptable-issuer list, so without a selection callback .NET may send none.
                handler.SslOptions.ClientCertificates = [currentCertificate];
                handler.SslOptions.LocalCertificateSelectionCallback = (_, _, _, _, _) => currentCertificate;
            }
            using var http = new HttpClient(handler) { BaseAddress = identity.ServerUri, Timeout = TimeSpan.FromSeconds(30) };
            if (args[1] == "rotate" && identity.Pending is null)
            {
                using var rotate = new HttpRequestMessage(HttpMethod.Post, "/api/agent/credential/rotate");
                rotate.Headers.TryAddWithoutValidation("Authorization", identity.Current.ToAuthorizationHeaderValue());
                using var response = await http.SendAsync(rotate, cancellationToken).ConfigureAwait(false);
                Ensure(response);
                var issued = await response.Content.ReadFromJsonAsync<IssuedAgentCredential>(cancellationToken: cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException(AgentText.Get(AgentMessage.CertificateRotationInvalid));
                identity = identity.WithPending(new AgentStoredCredential(issued.CredentialId, issued.Secret, issued.Generation));
                await store.SaveAsync(identity, cancellationToken).ConfigureAwait(false);
            }
            var credential = identity.Pending ?? identity.Current;
            if (!await RequestAsync(http, credential, directory, password, cancellationToken).ConfigureAwait(false)) throw new InvalidOperationException(AgentText.Get(AgentMessage.CertificateRejected));
            if (identity.Pending is not null)
            {
                using var savedCertificate = AgentMtlsTransport.LoadCertificate(Path.Combine(directory, CertificateFileName), password);
                using var confirmHandler = new SocketsHttpHandler { AllowAutoRedirect = false };
                confirmHandler.SslOptions.ClientCertificates = [savedCertificate];
                using var confirmClient = new HttpClient(confirmHandler) { BaseAddress = identity.ServerUri, Timeout = TimeSpan.FromSeconds(30) };
                using var confirmed = await confirmClient.PostAsync("/api/agent/credential/confirm", null, cancellationToken).ConfigureAwait(false);
                Ensure(confirmed);
                await store.SaveAsync(identity.WithPendingPromoted(), cancellationToken).ConfigureAwait(false);
            }
            Console.WriteLine(AgentText.Get(AgentMessage.CertificateSaved));
            return 0;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException or CryptographicException or HttpRequestException or JsonException or AgentCredentialStoreException or AgentEnrollmentException or OperationCanceledException)
        {
            Console.Error.WriteLine(AgentText.Get(AgentMessage.CertificateFailed));
            return 1;
        }
    }

    private static void Ensure(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException(AgentText.Get(AgentMessage.CertificateRejected));
    }

    /// <summary>Issues the client certificate once; false when the backend has no certificate authority (mTLS not configured), so no certificate is required.</summary>
    internal static async Task<bool> EnsureAsync(HttpClient http, IAgentCredentialStore store, string directory, string password, CancellationToken cancellationToken)
    {
        var identity = await store.LoadAsync(cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException(AgentText.Get(AgentMessage.CertificateEnrollFirst));
        if (File.Exists(Path.Combine(directory, CertificateFileName))) return true;
        return await RequestAsync(http, identity.Current, directory, password, cancellationToken).ConfigureAwait(false);
    }

    internal const string CertificateFileName = "client-certificate.pfx";

    internal static X509Certificate2? LoadStored(string directory, string password) =>
        File.Exists(Path.Combine(directory, CertificateFileName)) ? AgentMtlsTransport.LoadCertificate(Path.Combine(directory, CertificateFileName), password) : null;

    private static async Task<bool> RequestAsync(HttpClient http, AgentStoredCredential credential, string directory, string password, CancellationToken cancellationToken)
    {
        using var key = RSA.Create(3072);
        var request = new CertificateRequest("CN=backup-agent", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var enroll = new HttpRequestMessage(HttpMethod.Post, "/api/agent/certificate/enroll") { Content = JsonContent.Create(new { signingRequestPem = request.CreateSigningRequestPem() }) };
        enroll.Headers.TryAddWithoutValidation("Authorization", credential.ToAuthorizationHeaderValue());
        using var enrolled = await http.SendAsync(enroll, cancellationToken).ConfigureAwait(false);
        if (enrolled.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable) return false;
        Ensure(enrolled);
        using var json = await enrolled.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken).ConfigureAwait(false);
        using var publicCertificate = X509Certificate2.CreateFromPem(json!.RootElement.GetProperty("certificatePem").GetString()!);
        using var certificate = publicCertificate.CopyWithPrivateKey(key);
        await AgentCertificateRenewalService.SavePfxAtomicallyAsync(certificate, Path.Combine(directory, CertificateFileName), password, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
