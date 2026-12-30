using System.Net;
using System.Text.Json;
using BackupPlatform.Agent.Core.Backup;
using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Agent.Transport;

public sealed class HttpRetainedUploadAborter(HttpClient http, AgentBackendEndpoint endpoint, IAgentCredentialStore identities) : IRetainedUploadAborter
{
    public async Task AbortAsync(Guid attemptId, RetainedUpload upload, CancellationToken cancellationToken)
    {
        if (upload.StorageProvider == AgentStorageProviders.GoogleDrive) return;
        if (upload.StorageProvider is not (AgentStorageProviders.S3 or AgentStorageProviders.Sftp or AgentStorageProviders.Smb or AgentStorageProviders.Ftp))
            throw new StorageException(StorageFailureKind.NotSupported, "The journaled upload cannot be removed for this storage.");
        if (!ManagedBackupLayout.TryParseStorageKey(upload.Key, out var layout) || layout is null || layout.AttemptId != attemptId)
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "The journaled upload key does not belong to the attempt.");
        var identity = await identities.LoadAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new StorageException(StorageFailureKind.AccessDenied, "The agent identity is unavailable.");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint.BaseUri, $"api/agent/tasks/{attemptId:D}/storage/abort-access"));
        request.Headers.TryAddWithoutValidation("Authorization", identity.Current.ToAuthorizationHeaderValue());
        request.Headers.TryAddWithoutValidation(AgentProtocolHeader.Name, AgentProtocol.Current.ToString());
        request.Headers.TryAddWithoutValidation(TaskStorageProtocol.DestinationHeader, upload.DestinationId.ToString("D"));
        if (upload.StorageProvider != AgentStorageProviders.S3)
        {
            request.Headers.TryAddWithoutValidation(TaskStorageProtocol.KeyHeader, upload.Key);
            request.Headers.TryAddWithoutValidation(TaskStorageProtocol.ProviderStateHeader, upload.ProviderState);
        }
        try
        {
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                if (upload.StorageProvider is AgentStorageProviders.Smb or AgentStorageProviders.Ftp && response.StatusCode == HttpStatusCode.Conflict
                    && await IsCleanupFailureAsync(response, cancellationToken).ConfigureAwait(false)) return;
                throw new StorageException(StorageFailureKind.AccessDenied, "The backend refused abort access.");
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            throw new StorageException(StorageFailureKind.NetworkUnavailable, "The backend is unavailable.", exception);
        }
    }

    private static async Task<bool> IsCleanupFailureAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            return document.RootElement.TryGetProperty("error", out var error) && error.GetString() == "cleanup_failed";
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
