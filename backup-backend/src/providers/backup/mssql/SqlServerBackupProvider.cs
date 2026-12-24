using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL.Backup;
using BackupPlatform.BackupProviders.MSSQL.Capabilities;
using BackupPlatform.BackupProviders.MSSQL.Connectivity;
using BackupPlatform.BackupProviders.MSSQL.Discovery;
using BackupPlatform.BackupProviders.MSSQL.PreChecks;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.BackupProviders.MSSQL;

public sealed partial class SqlServerBackupProvider : IDatabaseBackupProvider
{
    private readonly ILogger<SqlServerBackupProvider> _logger;
    private readonly IReadOnlyList<ISqlServerPreCheckExtension> _extensions;
    private readonly TimeProvider _time;
    private readonly SqlServerExecutionSettings _settings;

    public SqlServerBackupProvider(
        ILogger<SqlServerBackupProvider> logger,
        IEnumerable<ISqlServerPreCheckExtension>? extensions = null,
        TimeProvider? timeProvider = null)
        : this(logger, extensions, timeProvider, SqlServerExecutionSettings.Default)
    {
    }

    internal SqlServerBackupProvider(
        ILogger<SqlServerBackupProvider> logger,
        IEnumerable<ISqlServerPreCheckExtension>? extensions,
        TimeProvider? timeProvider,
        SqlServerExecutionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(settings);
        _logger = logger;
        _extensions = extensions?.ToArray() ?? [];
        _time = timeProvider ?? TimeProvider.System;
        _settings = settings;
    }

    public DatabaseEngineId Engine => DatabaseEngineId.MsSql;

    private SqlServerBackupExecutor Executor(TimeProvider? clock) => new(_logger, clock ?? _time, _settings);

    public async Task<SqlServerInstanceDiscovery> DiscoverSqlServerAsync(
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(credential);

        await using var session = await SqlServerSession.OpenAsync(connection, credential, _logger, cancellationToken).ConfigureAwait(false);
        var instance = await SqlServerDiscovery.ReadInstanceAsync(session, cancellationToken).ConfigureAwait(false);
        var databases = await SqlServerDiscovery.ListDatabasesAsync(session, cancellationToken).ConfigureAwait(false);
        return new SqlServerInstanceDiscovery(instance, databases);
    }

    public async Task<DatabaseInstanceDiscovery> DiscoverAsync(
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        CancellationToken cancellationToken)
    {
        var discovery = await DiscoverSqlServerAsync(connection, credential, cancellationToken).ConfigureAwait(false);
        var instanceCapabilities = SqlServerCapabilityEvaluator.EvaluateInstance(discovery.Instance);

        var instance = discovery.Instance;
        return new DatabaseInstanceDiscovery(
            SqlServerInstanceInfoMapping.ToInstanceInfo(instance),
            instanceCapabilities,
            discovery.Databases
                .Select(database => new DatabaseInfo(
                    database.Name,
                    database.IsSystem,
                    database.State switch
                    {
                        SqlServerDatabaseState.Online => DatabaseAvailability.Online,
                        SqlServerDatabaseState.Unknown => DatabaseAvailability.Unknown,
                        _ => DatabaseAvailability.Unavailable
                    },
                    SqlServerCapabilityEvaluator.EvaluateDatabase(instanceCapabilities, database),
                    database.RecoveryModel switch
                    {
                        SqlServerRecoveryModel.Simple => "Simple",
                        SqlServerRecoveryModel.Full => "Full",
                        SqlServerRecoveryModel.BulkLogged => "BulkLogged",
                        _ => "Unknown"
                    }))
                .ToArray());
    }

    public async Task<BackupPreCheckReport> PreCheckFullBackupAsync(
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        FullBackupPreCheckRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(request);

        SqlServerSession? session = null;
        DatabaseProviderException? connectFailure = null;
        try
        {
            session = await SqlServerSession.OpenAsync(connection, credential, _logger, cancellationToken).ConfigureAwait(false);
        }
        catch (DatabaseProviderException exception)
        {
            connectFailure = exception;
        }

        SqlServerInstanceInfo? instance = null;
        SqlServerDatabaseInfo? database = null;
        var permission = SqlServerBackupPermission.Unknown;
        var verifyPermission = SqlServerBackupPermission.Unknown;
        DatabaseProviderException? metadataFailure = null;
        SqlServerStagingFacts? staging = null;

        if (session is not null)
        {
            await using (session.ConfigureAwait(false))
            {
                try
                {
                    instance = await SqlServerDiscovery.ReadInstanceAsync(session, cancellationToken).ConfigureAwait(false);
                    if (SqlServerFullBackupPreCheck.InstanceMatches(connection.Endpoint.ExpectedInstanceName, instance.InstanceName))
                    {
                        database = await SqlServerDiscovery.FindDatabaseAsync(session, request.DatabaseName, cancellationToken).ConfigureAwait(false);
                        if (database is { State: SqlServerDatabaseState.Online })
                        {
                            permission = await SqlServerDiscovery.ProbeBackupPermissionAsync(session, request.DatabaseName, cancellationToken)
                                .ConfigureAwait(false);
                        }

                        if (database is not null)
                        {
                            verifyPermission = await SqlServerDiscovery.ProbeVerifyPermissionAsync(session, cancellationToken).ConfigureAwait(false);
                        }

                        if (instance is not null && database is not null && request.Staging is { } stagingArea)
                        {
                            var pathFormatUsable = SqlServerFullBackupPreCheck.CheckStagingPathFormat(stagingArea.ServerDirectory, instance.HostPlatform).Status
                                != BackupPreCheckStatus.Failed;
                            staging = await SqlServerStagingProbe.GatherAsync(session, request, database, pathFormatUsable, _logger, cancellationToken)
                                .ConfigureAwait(false);
                        }
                    }
                }
                catch (DatabaseProviderException exception)
                {
                    metadataFailure = exception;
                }
            }
        }

        var items = new List<BackupPreCheckItem>(SqlServerFullBackupPreCheck.Evaluate(
            new SqlServerPreCheckFacts(connectFailure, metadataFailure, instance, database, permission, staging, verifyPermission, connection.Endpoint.ExpectedInstanceName), request));

        if (instance is not null && database is not null && metadataFailure is null)
        {
            var context = new SqlServerPreCheckContext(request, instance, database);
            foreach (var extension in _extensions)
            {
                items.AddRange(await RunExtensionAsync(extension, context, cancellationToken).ConfigureAwait(false));
            }
        }

        return new BackupPreCheckReport(items);
    }

    public Task<FullBackupResult> ExecuteFullBackupAsync(
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        FullBackupRequest request,
        IProgress<BackupProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(request);
        return Executor(request.Clock).ExecuteAsync(connection, credential, request, progress, cancellationToken);
    }

    internal Task<SqlServerVerifyOutcome> VerifyBackupFileAsync(
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        DatabaseServerPath serverFile,
        bool checksumApplied,
        TimeSpan timeout,
        CancellationToken cancellationToken) =>
        Executor(null).VerifyFileAsync(connection, credential, serverFile, checksumApplied, timeout, cancellationToken);

    private async Task<IReadOnlyList<BackupPreCheckItem>> RunExtensionAsync(
        ISqlServerPreCheckExtension extension,
        SqlServerPreCheckContext context,
        CancellationToken cancellationToken)
    {
        try
        {
            return await extension.CheckAsync(context, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogExtensionFailed(exception, extension.GetType().Name);
            return
            [
                new BackupPreCheckItem(
                    $"extension.{extension.GetType().Name.ToLowerInvariant()}",
                    BackupPreCheckStatus.Failed,
                    SqlServerPreCheckReasons.ExtensionFailed,
                    "A pre-check extension failed unexpectedly. Details are in the agent log.")
            ];
        }
    }

    [LoggerMessage(EventId = 10, Level = LogLevel.Error, Message = "SQL Server pre-check extension failed: Extension={Extension}")]
    private partial void LogExtensionFailed(Exception exception, string extension);
}
