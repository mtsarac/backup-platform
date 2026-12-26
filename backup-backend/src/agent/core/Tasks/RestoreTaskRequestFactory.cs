using BackupPlatform.Agent.Core.Restore;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Agent.Core.Tasks;

public sealed class RestoreTaskRequestFactory(
    IBackupTaskCredentialResolver credentials,
    IEnumerable<StagingArea> stagingAreas,
    ITaskStorageProviderFactory? storageFactory = null, LocalVolumes? volumes = null, IArtifactKeyClient? artifactKeys = null, bool centralUpload = false)
{
    private const int MaxDatabaseNameLength = 128;
    private const int MaxHostLength = 253;

    private readonly StagingArea? _staging = stagingAreas.SingleOrDefault();

    public async ValueTask<DatabaseRestorePipelineRequest> CreateAsync(RestoreTaskSnapshot task, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        var staging = ValidateAndResolveStaging(task);
        if (task.Purpose is not ("Execution" or "Precheck" or "Verification"))
        {
            throw new RestoreTaskRequestException(RestoreAgentFailureCodes.InvalidConfiguration);
        }
        var verification = task.Purpose == "Verification";
        if (verification && (task.Mode != "NewDatabase" || !RestoreDatabaseNames.IsVerificationName(task.DatabaseName)))
        {
            throw new RestoreTaskRequestException(RestoreAgentFailureCodes.InvalidConfiguration);
        }
        var mode = verification ? DatabaseRestoreMode.IsolatedVerification : ParseMode(task.Mode);

        var parts = new List<DatabaseRestorePartRequest>(task.Parts.Count);
        foreach (var part in task.Parts.OrderBy(part => part.Ordinal))
        {
            try
            {
                var decryption = part.Source.Format == ArtifactFormats.Bpe2
                    ? new ArtifactDecryption(new ContentChecksum(ChecksumAlgorithm.Sha256, part.Source.SourceChecksum),
                        token => artifactKeys!
                            .UnwrapAsync(task.AttemptId, task.LeaseToken, task.OperationId, part.ArtifactId, token))
                    : null;
                if (part.Source.Format == ArtifactFormats.Bpe2 && artifactKeys is null) throw new ArgumentException("Encrypted backups are not supported by this agent.");
                parts.Add(new DatabaseRestorePartRequest
                {
                    Storage = new StorageProviderId(part.Source.StorageProvider),
                    StorageKey = new StorageObjectKey(part.Source.StorageKey),
                    ExpectedSizeBytes = part.Source.SizeBytes,
                    ExpectedChecksum = new ContentChecksum(ChecksumAlgorithm.Sha256, part.Source.Checksum),
                    Decryption = decryption,
                    BackupType = part.BackupType,
                    StorageOverride = part.Source.Access is "BackendRelayed" or "AgentDirect"
                        ? (storageFactory ?? throw new RestoreTaskRequestException(RestoreAgentFailureCodes.AgentNotConfigured)).CreateRestore(task, part)
                        : centralUpload && part.Source.Access == "CentralStorage"
                            ? (storageFactory ?? throw new RestoreTaskRequestException(RestoreAgentFailureCodes.AgentNotConfigured)).CreateRestore(task, part)
                            : LocalVolumeOverride(part.Source)
                });
            }
            catch (ArgumentException)
            {
                throw new RestoreTaskRequestException(RestoreAgentFailureCodes.InvalidConfiguration);
            }
        }

        DatabaseConnectionSettings connection;
        try
        {
            connection = new DatabaseConnectionSettings(new DatabaseEndpoint(task.Target.Host, task.Target.Port),
                new DatabaseConnectionOptions(requireEncryption: task.Target.Encrypt, trustServerCertificate: task.Target.TrustServerCertificate));
        }
        catch (ArgumentException)
        {
            throw new RestoreTaskRequestException(RestoreAgentFailureCodes.InvalidConfiguration);
        }

        var credential = task.Target.IntegratedSecurity
            ? IntegratedDatabaseCredential.Instance
            : await ResolveCredentialAsync(task.Target.DatabaseCredentialReference!, cancellationToken).ConfigureAwait(false);
        if (task.Engine == "postgres" && credential is not PasswordDatabaseCredential)
            throw new RestoreTaskRequestException(RestoreAgentFailureCodes.InvalidConfiguration);

        try
        {
            return new DatabaseRestorePipelineRequest(
                new DatabaseEngineId(task.Engine), connection, credential, task.DatabaseName, mode, staging, task.TenantId, parts,
                task.Options.TerminateActiveConnections, task.Options.VerifyChecksum, task.Options.VerifyBackup,
                purpose: task.Purpose switch
                {
                    "Precheck" => RestorePipelinePurpose.Precheck,
                    "Verification" => RestorePipelinePurpose.Verification,
                    _ => RestorePipelinePurpose.Execution
                },
                stopAt: task.StopAt)
            {
                Files = task.Options.Files is { } files ? new FileRestoreSelection(files.Paths, files.RelativeDirectory, task.Options.SourcePaths) : null,
                EndOfLogAfterClockChange = task.EndOfLogAfterClockChange,
                ClockChangeMinutes = task.ClockChangeMinutes
            };
        }
        catch (ArgumentException)
        {
            throw new RestoreTaskRequestException(RestoreAgentFailureCodes.InvalidConfiguration);
        }
    }

    public async ValueTask<RestoreDiscoveryRequest> CreateDiscoveryAsync(RestoreTaskSnapshot task, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        RequireSupportedVersion(task);
        if (task.Purpose != "Discovery" || !HasValidIdentityAndTarget(task))
        {
            throw new RestoreTaskRequestException(RestoreAgentFailureCodes.InvalidConfiguration);
        }

        DatabaseConnectionSettings connection;
        try
        {
            connection = new DatabaseConnectionSettings(new DatabaseEndpoint(task.Target.Host, task.Target.Port),
                new DatabaseConnectionOptions(requireEncryption: task.Target.Encrypt, trustServerCertificate: task.Target.TrustServerCertificate));
        }
        catch (ArgumentException)
        {
            throw new RestoreTaskRequestException(RestoreAgentFailureCodes.InvalidConfiguration);
        }

        var credential = task.Target.IntegratedSecurity
            ? IntegratedDatabaseCredential.Instance
            : await ResolveCredentialAsync(task.Target.DatabaseCredentialReference!, cancellationToken).ConfigureAwait(false);
        if (task.Engine == "postgres" && credential is not PasswordDatabaseCredential)
            throw new RestoreTaskRequestException(RestoreAgentFailureCodes.InvalidConfiguration);
        return new RestoreDiscoveryRequest(new DatabaseEngineId(task.Engine), connection, credential);
    }

    internal async ValueTask<(DatabaseConnectionSettings Connection, DatabaseCredential Credential)> CreateCleanupTargetAsync(RestoreCleanupSnapshot task, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (task.Version != 1 || task.OperationId == Guid.Empty || task.TenantId == Guid.Empty || task.LeaseToken == Guid.Empty || task.Engine is not (DatabaseEngineKeys.MsSql or DatabaseEngineKeys.PostgreSql)
            || task.Target is null || (task.Engine == "postgres" && task.Target.IntegratedSecurity)
            || string.IsNullOrWhiteSpace(task.Target.Host) || task.Target.Host.Length > MaxHostLength || task.Target.Host.Any(char.IsControl)
            || !BackupTaskRequestFactory.HasValidAuthentication(task.Target.IntegratedSecurity, task.Target.DatabaseCredentialReference))
        {
            throw new RestoreTaskRequestException(RestoreAgentFailureCodes.InvalidConfiguration);
        }

        DatabaseConnectionSettings connection;
        try
        {
            connection = new DatabaseConnectionSettings(new DatabaseEndpoint(task.Target.Host, task.Target.Port),
                new DatabaseConnectionOptions(requireEncryption: task.Target.Encrypt, trustServerCertificate: task.Target.TrustServerCertificate));
        }
        catch (ArgumentException)
        {
            throw new RestoreTaskRequestException(RestoreAgentFailureCodes.InvalidConfiguration);
        }

        var credential = task.Target.IntegratedSecurity
            ? IntegratedDatabaseCredential.Instance
            : await ResolveCredentialAsync(task.Target.DatabaseCredentialReference!, cancellationToken).ConfigureAwait(false);
        if (task.Engine == "postgres" && credential is not PasswordDatabaseCredential)
        {
            throw new RestoreTaskRequestException(RestoreAgentFailureCodes.InvalidConfiguration);
        }
        return (connection, credential);
    }

    private static bool HasValidIdentityAndTarget(RestoreTaskSnapshot task) =>
        task.OperationId != Guid.Empty && task.AttemptId != Guid.Empty && task.TenantId != Guid.Empty
        && DatabaseEngineKeys.IsValid(task.Engine)
        && task.LeaseToken != Guid.Empty && task.Target is not null
        && (task.Engine != "postgres" || !task.Target.IntegratedSecurity)
        && !string.IsNullOrWhiteSpace(task.Target.Host) && task.Target.Host.Length <= MaxHostLength
        && !task.Target.Host.Any(char.IsControl)
        && BackupTaskRequestFactory.HasValidAuthentication(task.Target.IntegratedSecurity, task.Target.DatabaseCredentialReference);

    private StagingArea ValidateAndResolveStaging(RestoreTaskSnapshot task)
    {
        RequireSupportedVersion(task);

        if (!HasValidIdentityAndTarget(task)
            || task.Options is null || !HasValidParts(task.Parts)
            || string.IsNullOrWhiteSpace(task.DatabaseName) || task.DatabaseName.Length > MaxDatabaseNameLength || task.DatabaseName.Any(char.IsControl)
            || task.Engine == "postgres" && System.Text.Encoding.UTF8.GetByteCount(task.DatabaseName) > 63
            || task.Engine == DatabaseEngineKeys.FileSystem && (task.Target.Host != "localhost" || task.Target.Port is not null || !task.Target.IntegratedSecurity || task.Options.TerminateActiveConnections)
            || task.Engine != DatabaseEngineKeys.FileSystem && task.Options.Files is not null)
        {
            throw new RestoreTaskRequestException(RestoreAgentFailureCodes.InvalidConfiguration);
        }

        if (task.StagingReference != "default")
        {
            throw new RestoreTaskRequestException(RestoreAgentFailureCodes.InvalidConfiguration);
        }

        return _staging ?? throw new RestoreTaskRequestException(RestoreAgentFailureCodes.AgentNotConfigured);
    }

    private static void RequireSupportedVersion(RestoreTaskSnapshot task)
    {
        if (!RestoreTaskProtocol.IsSupported(task.Version))
        {
            throw new RestoreTaskRequestException(RestoreAgentFailureCodes.ProtocolVersionUnsupported);
        }
    }

    private bool HasValidParts(IReadOnlyList<RestoreTaskPart> parts) =>
        parts.Count > 0
        && parts.Select((part, index) => part.Ordinal == index + 1).All(valid => valid)
        && parts.All(part => part.ArtifactId != Guid.Empty && part.ReplicaId != Guid.Empty && part.Source is not null && HasValidSource(part.Source));

    private bool HasValidSource(RestoreTaskSource source) =>
        source.SizeBytes > 0
        && source.Format is ArtifactFormats.Plain or ArtifactFormats.Bpe2
        && string.Equals(source.ChecksumAlgorithm, "sha256", StringComparison.Ordinal)
        && ((source.Access, source.StorageProvider, source.StorageExecutionLocation) is
            ("AgentLocal", "local", "Agent") or ("CentralStorage", "central", "Backend")
            || (source.Access, source.StorageProvider, source.StorageExecutionLocation) is ("BackendRelayed" or "AgentDirect", AgentStorageProviders.Sftp or AgentStorageProviders.GoogleDrive or AgentStorageProviders.S3 or AgentStorageProviders.Smb, "Backend" or "Agent")
            && Guid.TryParse(source.StorageTarget, out var connectionId) && connectionId != Guid.Empty
            && storageFactory is not null);

    private IStorageProvider? LocalVolumeOverride(RestoreTaskSource source)
    {
        if (source.Access != "AgentLocal" || source.StorageTarget is not { Length: > 0 } target || target == LocalVolumes.DefaultName) return null;
        return volumes?.Resolve(target) ?? throw new RestoreTaskRequestException(RestoreAgentFailureCodes.AgentNotConfigured);
    }

    private static DatabaseRestoreMode ParseMode(string mode) => mode switch
    {
        "NewDatabase" => DatabaseRestoreMode.NewDatabase,
        "ReplaceExistingDatabase" => DatabaseRestoreMode.ReplaceExistingDatabase,
        _ => throw new RestoreTaskRequestException(RestoreAgentFailureCodes.InvalidConfiguration)
    };

    private async ValueTask<DatabaseCredential> ResolveCredentialAsync(string reference, CancellationToken cancellationToken)
    {
        try
        {
            return await credentials.ResolveAsync(reference, cancellationToken).ConfigureAwait(false)
                ?? throw new RestoreTaskRequestException(RestoreAgentFailureCodes.InvalidConfiguration);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            throw new RestoreTaskRequestException(RestoreAgentFailureCodes.InvalidConfiguration);
        }
    }
}

internal sealed class RestoreTaskRequestException(string failureCode) : Exception("The restore task cannot be executed by this agent.")
{
    public string FailureCode { get; } = failureCode;
}
