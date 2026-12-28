
using System.Security.Cryptography;
using BackupPlatform.Agent.Core.Backup;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Encryption;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Agent.Core.Tasks;

public sealed class BackupTaskRequestFactory(IBackupTaskCredentialResolver credentials, IEnumerable<StagingArea> stagingAreas,
    ITaskStorageProviderFactory? storageFactory = null, Func<BackupTaskSnapshot, IUploadBandwidth>? uploadBandwidth = null, LocalVolumes? volumes = null, TimeSpan? uploadStallTimeout = null,
    bool centralUpload = false)
{
    private readonly StagingArea? _staging = stagingAreas.SingleOrDefault();

    public async ValueTask<DatabaseBackupPipelineRequest> CreateAsync(BackupTaskSnapshot task, CancellationToken cancellationToken)
    {
        var configuration = task.Configuration;
        ValidateConfiguration(configuration);
        if (task.MaxArtifactBytes is < 0) throw new ArgumentException("The artifact byte limit is invalid.");
        var staging = _staging ?? throw new AgentNotConfiguredException();
        var connection = new DatabaseConnectionSettings(new DatabaseEndpoint(configuration.Host, configuration.Port),
            new DatabaseConnectionOptions(requireEncryption: configuration.Encrypt, trustServerCertificate: configuration.TrustServerCertificate));
        ArgumentNullException.ThrowIfNull(configuration.StoragePrefix);
        var scope = ManagedBackupLayout.AttemptScope(task.TenantId, task.JobId, task.RunId, task.AttemptId);
        var prefix = new StorageObjectKey(configuration.StoragePrefix.Length == 0 ? scope : $"{configuration.StoragePrefix}/{scope}");
        var options = new FullBackupOptions(configuration.CopyOnly ? BackupOptionMode.Required : BackupOptionMode.Off,
            ParsePolicy(configuration.ChecksumPolicy), ParsePolicy(configuration.CompressionPolicy))
        {
            Files = configuration.Files is { } files ? new FileBackupSelection(files.Paths, files.Includes, files.Excludes, files.SymlinkPolicy) : null
        };
        var credential = configuration.IntegratedSecurity
            ? IntegratedDatabaseCredential.Instance
            : await ResolveCredentialAsync(configuration.DatabaseCredentialReference!, cancellationToken).ConfigureAwait(false);
        if (configuration.Engine == "postgres" && credential is not PasswordDatabaseCredential) throw new BackupTaskCredentialException();
        var targets = configuration.Destinations.Select(destination => new BackupPipelineDestination(
            new StorageProviderId(destination.StorageProvider),
            AgentStorageProviders.External(destination.StorageProvider) || centralUpload && destination.StorageProvider == AgentStorageProviders.Central
                ? (storageFactory ?? throw new AgentNotConfiguredException()).CreateBackup(task, destination)
                : destination.StorageProvider == AgentStorageProviders.Local && destination.StorageTarget is { } volume
                    ? volumes?.Resolve(volume) ?? throw new AgentNotConfiguredException()
                    : null,
            destination.StorageConnectionId,
            destination.IsPrimary)).ToArray();
        var primary = targets.Single(target => target.IsPrimary);
        var engineId = new DatabaseEngineId(configuration.Engine);
        return new DatabaseBackupPipelineRequest(engineId, connection, credential, configuration.Database,
            staging, primary.Storage, prefix, options)
        {
            StorageOverride = primary.StorageOverride,
            BackupType = ParseBackupType(task.BackupType),
            UploadStallTimeout = uploadStallTimeout ?? DatabaseBackupPipelineRequest.DefaultUploadStallTimeout,
            MaxArtifactBytes = task.MaxArtifactBytes,
            Destinations = targets,
            UploadBandwidth = uploadBandwidth?.Invoke(task),
            RequiredVerifiedReplicas = Math.Max(1, configuration.RequiredVerifiedReplicaCount),
            ReplicationPolicySatisfied = !configuration.EnforceThreeTwoOne ? null : results =>
            {
                var copies = configuration.Destinations.Where(destination => results.Any(result => result.State == BackupDestinationState.Verified
                    && result.Destination.ConnectionId == destination.StorageConnectionId && result.Destination.Storage.Value == destination.StorageProvider)).ToArray();
                return copies.Length >= 3 && copies.Where(d => d.MediaClass is not null).Select(d => d.MediaClass).Distinct().Count() >= 2
                    && configuration.SourceSite is not null && copies.Any(d => d.OffsiteVerified && d.Site is not null && d.Site != configuration.SourceSite)
                    && results.Count(result => result.State == BackupDestinationState.Verified) >= configuration.RequiredVerifiedReplicaCount;
            },
            Encryption = task.Encryption is { } encryption ? ToArtifactEncryption(encryption) : null
        };
    }

    private const int MinWrapKeyBits = 4096;

    private static ArtifactEncryption ToArtifactEncryption(BackupEncryptionInstruction instruction)
    {
        var recipients = new List<BpeRecipient>();
        try
        {
            foreach (var recipient in instruction.Recipients)
            {
                var type = recipient.Type switch
                {
                    BackupRecipientTypes.TenantWrap => BpeRecipientType.TenantWrap,
                    BackupRecipientTypes.PlatformRecovery => BpeRecipientType.PlatformRecovery,
                    BackupRecipientTypes.TenantRecovery => BpeRecipientType.TenantRecovery,
                    _ => throw new BackupTaskEncryptionException()
                };
                if (recipient.KeyVersion < 1 || recipients.Any(existing => existing.Type == type)) throw new BackupTaskEncryptionException();
                var key = RSA.Create();
                recipients.Add(new BpeRecipient(type, recipient.KeyVersion, key));
                try
                {
                    key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(recipient.PublicKeySpkiBase64), out _);
                }
                catch (Exception exception) when (exception is FormatException or CryptographicException or ArgumentException)
                {
                    throw new BackupTaskEncryptionException();
                }

                if (key.KeySize < MinWrapKeyBits || BpeKeyId.FromSpki(key.ExportSubjectPublicKeyInfo()) != recipient.KeyId) throw new BackupTaskEncryptionException();
            }

            if (recipients.Count(recipient => recipient.Type == BpeRecipientType.TenantWrap) != 1) throw new BackupTaskEncryptionException();
        }
        catch
        {
            foreach (var recipient in recipients) recipient.PublicKey.Dispose();
            throw;
        }

        return new ArtifactEncryption(instruction.Required, recipients);
    }

    private async ValueTask<DatabaseCredential> ResolveCredentialAsync(string reference, CancellationToken cancellationToken)
    {
        try
        {
            return await credentials.ResolveAsync(reference, cancellationToken).ConfigureAwait(false)
                ?? throw new BackupTaskCredentialException();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            throw new BackupTaskCredentialException();
        }
    }

    private void ValidateConfiguration(BackupExecutionConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (!DatabaseEngineKeys.IsValid(configuration.Engine) || configuration.StagingReference != "default"
            || string.IsNullOrWhiteSpace(configuration.Database) || configuration.Database.Length > 128
            || configuration.Database.Any(char.IsControl) || configuration.Host is null || configuration.Host.Length > 253
            || configuration.Engine == "postgres" && (configuration.Database != configuration.Database.Trim() || System.Text.Encoding.UTF8.GetByteCount(configuration.Database) > 63 || configuration.IntegratedSecurity))
        {
            throw new ArgumentException("The backup configuration is unsupported.");
        }
        if (configuration.Engine == DatabaseEngineKeys.FileSystem)
        {
            if (configuration.Host != "localhost" || configuration.Port is not null || !configuration.IntegratedSecurity || configuration.DatabaseCredentialReference is not null || configuration.Files is null)
                throw new ArgumentException("File sources must be local configured references.");
            var files = configuration.Files;
            if (files.Paths is null || files.Paths.Count is < 1 or > 256 || files.Includes is null || files.Excludes is null || files.Includes.Count > 256 || files.Excludes.Count > 256
                || files.SymlinkPolicy is not ("Skip" or "Preserve")) throw new ArgumentException("Invalid file selection.");
            foreach (var path in files.Paths) ValidateRelativePath(path, allowRoot: true);
            foreach (var pattern in files.Includes.Concat(files.Excludes)) ValidateRelativePath(pattern, allowRoot: false, allowEscapes: true);
        }
        else if (configuration.Files is not null) throw new ArgumentException("File selection is not valid for a database backup.");

        var destinations = configuration.Destinations ?? throw new ArgumentException("The destination set is invalid.");
        if (destinations.Count(destination => destination.IsPrimary) != 1
            || configuration.RequiredVerifiedReplicaCount < 1 || configuration.RequiredVerifiedReplicaCount > destinations.Count
            || destinations.Select(destination => (destination.StorageProvider, destination.StorageConnectionId)).Distinct().Count() != destinations.Count)
        {
            throw new ArgumentException("The destination set is invalid.");
        }
        foreach (var destination in destinations)
        {
            if (destination.StorageProvider is not (AgentStorageProviders.Local or AgentStorageProviders.Central) && !AgentStorageProviders.External(destination.StorageProvider))
            {
                throw new ArgumentException("The destination storage provider is unsupported.");
            }
            if (destination.StorageTarget is not null && (destination.StorageProvider != AgentStorageProviders.Local || !LocalVolumes.IsNamedTarget(destination.StorageTarget) && volumes?.IsValidTarget(destination.StorageTarget) != true))
            {
                throw new ArgumentException("The destination storage target is invalid.");
            }
            if (destination.StorageExecutionLocation is not ("Backend" or "Agent"))
            {
                throw new ArgumentException("The destination storage execution location is unsupported.");
            }
            if (AgentStorageProviders.External(destination.StorageProvider))
            {
                if (destination.StorageConnectionId is null || destination.StorageConnectionId == Guid.Empty || configuration.StoragePrefix != string.Empty)
                {
                    throw new ArgumentException("The external storage configuration is invalid.");
                }
                if (!destination.Direct && destination.StorageExecutionLocation != "Backend")
                {
                    throw new ArgumentException("The backend-relayed storage configuration is invalid.");
                }
            }
        }
        if (!HasValidAuthentication(configuration.IntegratedSecurity, configuration.DatabaseCredentialReference))
        {
            throw new ArgumentException("Authentication requires either integrated security or a named local credential.");
        }
    }
    private static void ValidateRelativePath(string path, bool allowRoot, bool allowEscapes = false)
    {
        if (allowRoot && path == ".") return;
        if (string.IsNullOrWhiteSpace(path) || path.Length > 1024 || path.StartsWith('/') || path.Contains(':') || path.Any(char.IsControl)
            || (!allowEscapes && path.Contains('\\'))
            || (allowEscapes && !IsValidEscapedPattern(path))
            || path.Split('/').Any(part => part is "" or "." or "..")) throw new ArgumentException("File paths and filters must be confined relative forward-slash paths.");
    }

    private static bool IsValidEscapedPattern(string pattern)
    {
        for (var index = 0; index < pattern.Length; index++)
        {
            if (pattern[index] != '\\') continue;
            if (index + 1 >= pattern.Length || pattern[index + 1] is not ('*' or '?' or '[' or ']' or '\\')) return false;
            index++;
        }
        return true;
    }

    internal static bool HasValidAuthentication(bool integratedSecurity, string? credentialReference) =>
        integratedSecurity
            ? credentialReference is null
            : !string.IsNullOrWhiteSpace(credentialReference)
                && credentialReference.Length <= 64
                && credentialReference.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');

    private static BackupOptionMode ParsePolicy(string value) => value switch
    {
        "Disabled" => BackupOptionMode.Off,
        "Preferred" => BackupOptionMode.IfSupported,
        "Required" => BackupOptionMode.Required,
        _ => throw new ArgumentException("The backup option policy is unsupported.")
    };

    private static DatabaseBackupType ParseBackupType(string value) => value switch
    {
        DatabaseBackupTypeNames.Full => DatabaseBackupType.Full,
        DatabaseBackupTypeNames.Differential => DatabaseBackupType.Differential,
        DatabaseBackupTypeNames.TransactionLog => DatabaseBackupType.TransactionLog,
        _ => throw new ArgumentException("The backup type is unsupported.")
    };
}

internal sealed class AgentNotConfiguredException : Exception;

internal sealed class BackupTaskCredentialException : Exception
{
}

internal sealed class BackupTaskEncryptionException : Exception
{
}
