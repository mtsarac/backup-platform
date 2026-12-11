#if AGENT_PLATFORM_WINDOWS
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using BackupPlatform.Agent.Core.Identity;
using Microsoft.Extensions.Hosting;

namespace BackupPlatform.Agent.Host;

internal sealed class WindowsEnrollmentWorker(string requestPath, string storeDirectory, string? instance, IHostApplicationLifetime lifetime) : BackgroundService
{
    private static readonly byte[] Entropy = "backup-platform/agent/enrollment-request/v1"u8.ToArray();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        var resultPath = Path.Combine(Path.GetDirectoryName(requestPath)!, "result.json");
        var success = false;
        var message = "Service enrollment did not complete.";
        try
        {
            using var account = WindowsIdentity.GetCurrent();
            var expectedAccount = AgentInstance.WindowsServiceAccount(instance);
            if (!string.Equals(account.Name, expectedAccount, StringComparison.OrdinalIgnoreCase))
            {
                throw new AgentEnrollmentException($"Enrollment bootstrap must run as {expectedAccount} through the Windows Service installer.");
            }
            VerifyStaging(requestPath, account.User!);
            var protectedData = await File.ReadAllBytesAsync(requestPath, stoppingToken).ConfigureAwait(false);
            var plain = ProtectedData.Unprotect(protectedData, Entropy, DataProtectionScope.LocalMachine);
            File.Delete(requestPath);
            EnrollmentInput input;
            try
            {
                input = JsonSerializer.Deserialize<EnrollmentInput>(plain, JsonSerializerOptions.Web)
                    ?? throw new AgentEnrollmentException("The protected enrollment request is invalid.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
            using var lease = AgentEnrollmentLease.Acquire(storeDirectory);
            var store = AgentCredentialStoreFactory.Create(storeDirectory);
            var password = AgentMtlsPasswordFile.ResolveOrCreate();
            using var clientCertificate = AgentCertificateCommand.LoadStored(storeDirectory, password);
            using var http = AgentEnrollmentCommand.CreateHttpClient(clientCertificate);
            var enrollment = new AgentEnrollment(http, store);
            try
            {
                await enrollment.EnrollOrVerifyAsync(input.Server, input.Token, input.Name, stoppingToken).ConfigureAwait(false);
            }
            catch (AgentIdentityRejectedException) when (!string.IsNullOrEmpty(input.Token))
            {
                var saved = await store.LoadAsync(stoppingToken).ConfigureAwait(false)
                    ?? throw new AgentEnrollmentException(AgentText.Get(AgentMessage.ServiceIdentityMissing));
                File.Delete(Path.Combine(storeDirectory, AgentCertificateCommand.CertificateFileName));
                using var freshHttp = AgentEnrollmentCommand.CreateHttpClient();
                await new AgentEnrollment(freshHttp, store).ReEnrollAsync(saved.ServerUri.AbsoluteUri, input.Token, input.Name, stoppingToken).ConfigureAwait(false);
            }
            var identity = await store.LoadAsync(stoppingToken).ConfigureAwait(false) ?? throw new AgentEnrollmentException(AgentText.Get(AgentMessage.ServiceIdentityMissing));
            using var certificateHttp = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { BaseAddress = identity.ServerUri, Timeout = TimeSpan.FromSeconds(30) };
            try { await AgentCertificateCommand.EnsureAsync(certificateHttp, store, storeDirectory, password, stoppingToken).ConfigureAwait(false); }
            catch (Exception exception) when (exception is InvalidOperationException or HttpRequestException)
            {
                throw new AgentEnrollmentException(AgentText.Get(AgentMessage.CertificateFailed));
            }
            success = true;
            message = AgentText.Get(AgentMessage.ServiceIdentityVerified);
        }
        catch (Exception exception) when (exception is AgentEnrollmentException or AgentCredentialStoreException or ArgumentException
            or IOException or UnauthorizedAccessException or CryptographicException or JsonException or OperationCanceledException or InvalidOperationException or HttpRequestException)
        {
            message = exception switch
            {
                CryptographicException or JsonException or OperationCanceledException => AgentText.Get(AgentMessage.ServiceRequestUnreadable),
                InvalidOperationException or HttpRequestException => AgentText.Get(AgentMessage.CertificateFailed),
                _ => AgentEnrollmentCommand.SafeError(exception)
            };
        }
        finally
        {
            try
            {
                await File.WriteAllTextAsync(resultPath, JsonSerializer.Serialize(new { success, message }), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { success = false; }
            Environment.ExitCode = success ? 0 : 1;
            lifetime.StopApplication();
        }
    }

    private static void VerifyStaging(string path, SecurityIdentifier service)
    {
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        for (var current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new AgentEnrollmentException("The enrollment staging path must not traverse a reparse point.");
            }
        }
        FileSystemSecurity[] security = [new FileInfo(path).GetAccessControl(), new DirectoryInfo(Path.GetDirectoryName(path)!).GetAccessControl()];
        foreach (var descriptor in security)
        {
            if (descriptor.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner
                || (owner != service && owner != system && owner != admins))
            {
                throw new AgentEnrollmentException("The enrollment staging owner is not trusted.");
            }
            foreach (FileSystemAccessRule rule in descriptor.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType == AccessControlType.Allow && (rule.IdentityReference is not SecurityIdentifier sid
                    || (sid != service && sid != system && sid != admins)))
                {
                    throw new AgentEnrollmentException(AgentText.Get(AgentMessage.StagingPermissionsUntrusted));
                }
            }
        }
    }

    private sealed class EnrollmentInput
    {
        public string Server { get; init; } = string.Empty;
        public string? Token { get; init; }
        public string? Name { get; init; }
    }
}
#endif
