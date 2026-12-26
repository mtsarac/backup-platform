using System.Data.Common;
using BackupPlatform.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace BackupPlatform.Infrastructure.Persistence;

public static class DatabaseSessionSettings
{
    public const string TenantId = "app.tenant_id";
    public const string PlatformOperation = "app.platform_operation";
    public const string UserId = "app.user_id";
    public const string TenantIdSql = $"NULLIF(current_setting('{TenantId}', true), '')::uuid";
    public const string PlatformOperationSql = $"COALESCE(current_setting('{PlatformOperation}', true), '') = 'on'";
    public const string UserIdSql = $"NULLIF(current_setting('{UserId}', true), '')::uuid";
    public const string MigrationPlatformScopeSql = "SET LOCAL row_security = on; SELECT set_config('app.platform_operation', 'on', true);";

    internal static IInterceptor[] Interceptors { get; } = [new Commands(), new Transactions()];

    private const string PrefixStart = $"SELECT set_config('{TenantId}', ";

    private static (string TenantId, string PlatformOperation, string UserId) Values(PlatformDbContext context)
    {
        var (tenant, platform, user) = context.SessionScope;
        return (tenant?.Value.ToString("D") ?? string.Empty, platform ? "on" : string.Empty, user?.Value.ToString("D") ?? string.Empty);
    }

    private sealed class Commands : DbCommandInterceptor
    {
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Enclose(command, eventData);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Enclose(command, eventData);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Enclose(command, eventData);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Enclose(command, eventData);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            RefuseScalar(command, eventData);
            return result;
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            RefuseScalar(command, eventData);
            return ValueTask.FromResult(result);
        }

        public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
        {
            if (!IsEnclosed(command)) return result;
            try
            {
                result.NextResult();
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (!IsEnclosed(command)) return result;
            try
            {
                await result.NextResultAsync(cancellationToken);
                return result;
            }
            catch
            {
                await result.DisposeAsync();
                throw;
            }
        }

        private static bool IsEnclosed(DbCommand command) => command.CommandText.StartsWith(PrefixStart, StringComparison.Ordinal);

        private static bool NeedsSettings(DbCommand command, CommandEventData eventData) =>
            command.Transaction is null && eventData.CommandSource != CommandSource.Migrations;

        private static void Enclose(DbCommand command, CommandEventData eventData)
        {
            if (eventData.Context is not PlatformDbContext context || !NeedsSettings(command, eventData)) return;
            var (tenant, platform, user) = Values(context);
            command.CommandText = $"{PrefixStart}'{tenant}', true), set_config('{PlatformOperation}', '{platform}', true), set_config('{UserId}', '{user}', true);\n{command.CommandText}";
        }

        private static void RefuseScalar(DbCommand command, CommandEventData eventData)
        {
            if (eventData.Context is PlatformDbContext && NeedsSettings(command, eventData))
            {
                throw new NotSupportedException("A scalar command outside a transaction cannot carry the database session settings; open a transaction first.");
            }
        }
    }

    private sealed class Transactions : DbTransactionInterceptor
    {
        public override DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
        {
            if (eventData.Context is not PlatformDbContext context) return result;
            try
            {
                using var command = SettingsCommand(connection, result, context);
                command.ExecuteNonQuery();
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }

        public override async ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context is not PlatformDbContext context) return result;
            try
            {
                await using var command = SettingsCommand(connection, result, context);
                await command.ExecuteNonQueryAsync(cancellationToken);
                return result;
            }
            catch
            {
                await result.DisposeAsync();
                throw;
            }
        }

        private static DbCommand SettingsCommand(DbConnection connection, DbTransaction transaction, PlatformDbContext context)
        {
            var (tenant, platform, user) = Values(context);
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"SELECT set_config('{TenantId}', @tenant, true), set_config('{PlatformOperation}', @platform, true), set_config('{UserId}', @user, true)";
            Add(command, "tenant", tenant);
            Add(command, "platform", platform);
            Add(command, "user", user);
            return command;
        }

        private static void Add(DbCommand command, string name, string value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
    }
}
