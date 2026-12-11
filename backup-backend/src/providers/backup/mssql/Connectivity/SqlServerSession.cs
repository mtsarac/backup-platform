using BackupPlatform.BackupProviders.Abstractions.Database;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.BackupProviders.MSSQL.Connectivity;

internal sealed partial class SqlServerSession : IAsyncDisposable
{
    private static readonly TimeSpan ConnectGuardGrace = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan CancelRepeatInterval = TimeSpan.FromMilliseconds(250);

    private readonly SqlConnection _connection;
    private readonly int _commandTimeoutSeconds;
    private readonly ILogger _logger;

    private SqlServerSession(SqlConnection connection, int commandTimeoutSeconds, ILogger logger)
    {
        _connection = connection;
        _commandTimeoutSeconds = commandTimeoutSeconds;
        _logger = logger;
    }

    public static async Task<SqlServerSession> OpenAsync(
        DatabaseConnectionSettings settings,
        DatabaseCredential credential,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(logger);
        cancellationToken.ThrowIfCancellationRequested();

        SqlConnection connection;
        try
        {
            var builder = SqlServerConnectionStringFactory.Create(settings, credential);
            connection = new SqlConnection(builder.ConnectionString);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or NotSupportedException)
        {
            throw Translate(logger, "connection-configuration", exception, SqlServerOperationPhase.Connect, timedOut: false);
        }

        using var guard = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        guard.CancelAfter(settings.Options.ConnectTimeout + ConnectGuardGrace);
        try
        {
            await connection.OpenAsync(guard.Token).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            throw Translate(logger, "connect", exception, SqlServerOperationPhase.Connect, timedOut: exception is OperationCanceledException);
        }

        return new SqlServerSession(connection, (int)settings.Options.CommandTimeout.TotalSeconds, logger);
    }

    public async Task<IReadOnlyList<T>> QueryAsync<T>(
        string operation,
        string sql,
        Action<SqlParameterCollection>? bind,
        Func<SqlDataReader, T> map,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await using var command = _connection.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = _commandTimeoutSeconds;
            bind?.Invoke(command.Parameters);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var rows = new List<T>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add(map(reader));
            }

            return rows;
        }
        catch (Exception exception) when (exception is not DatabaseProviderException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw Translate(_logger, operation, exception, SqlServerOperationPhase.Command, timedOut: false);
        }
    }

    public Task ExecuteAsync(
        string sql,
        TimeSpan timeout,
        Action<SqlInfoMessageEventArgs>? onInfoMessage,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Factory.StartNew(
            () => ExecuteBlocking(sql, timeout, onInfoMessage, cancellationToken),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    private void ExecuteBlocking(string sql, TimeSpan timeout, Action<SqlInfoMessageEventArgs>? onInfoMessage, CancellationToken cancellationToken)
    {
        SqlInfoMessageEventHandler? handler = onInfoMessage is null ? null : (_, args) => onInfoMessage(args);
        if (handler is not null)
        {
            _connection.InfoMessage += handler;
        }

        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = (int)Math.Max(1, Math.Ceiling(timeout.TotalSeconds));

        using var finished = new ManualResetEventSlim();
        Task? canceller = null;
        using var registration = cancellationToken.Register(() =>
            canceller = Task.Run(async () =>
            {
                while (!finished.IsSet)
                {
                    command.Cancel();
                    await Task.Delay(CancelRepeatInterval).ConfigureAwait(false);
                }
            }));
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            command.ExecuteNonQuery();
        }
        finally
        {
            finished.Set();
            registration.Dispose();
            canceller?.Wait();
            if (handler is not null)
            {
                _connection.InfoMessage -= handler;
            }
        }
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();

    private static DatabaseProviderException Translate(
        ILogger logger,
        string operation,
        Exception exception,
        SqlServerOperationPhase phase,
        bool timedOut)
    {
        var (kind, message, number) = timedOut
            ? (DatabaseFailureKind.Timeout, SqlServerFailureClassifier.MessageFor(DatabaseFailureKind.Timeout), (int?)null)
            : SqlServerFailureClassifier.Classify(exception, phase);

        LogFailure(logger, exception, operation, kind, number);
        return new DatabaseProviderException(kind, message, exception);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning,
        Message = "SQL Server operation failed: Operation={Operation} Kind={Kind} SqlErrorNumber={SqlErrorNumber}")]
    private static partial void LogFailure(ILogger logger, Exception exception, string operation, DatabaseFailureKind kind, int? sqlErrorNumber);
}
