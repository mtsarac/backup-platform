using Microsoft.Data.SqlClient;

namespace BackupPlatform.IntegrationTests.Infrastructure;

public sealed class SqlServerDeadlockRetryTests
{
    private static string ConnectionString()
    {
        var server = MsSqlServer.FromEnvironment() ?? TestContainers.MsSqlServer;
        return new SqlConnectionStringBuilder
        {
            DataSource = $"tcp:{server.Host},{server.Port}", InitialCatalog = "tempdb", Encrypt = true, TrustServerCertificate = true, Pooling = false,
            UserID = server.User, Password = server.Password
        }.ConnectionString;
    }

    private static async Task NonQueryAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task TheVictimOfARealDeadlockIsRerunAndBothSidesComplete()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var first = $"##bp_deadlock_a_{suffix}";
        var second = $"##bp_deadlock_b_{suffix}";
        await using var setup = new SqlConnection(ConnectionString());
        await setup.OpenAsync();
        await NonQueryAsync(setup, $"CREATE TABLE {first} (id int); INSERT {first} VALUES (1); CREATE TABLE {second} (id int); INSERT {second} VALUES (1);");

        using var bothHoldTheirFirstLock = new Barrier(2);
        var attempts = new int[2];

        async Task Worker(int index, string own, string other)
        {
            await SqlServerDeadlockRetry.RunAsync(async () =>
            {
                attempts[index]++;
                await using var connection = new SqlConnection(ConnectionString());
                await connection.OpenAsync();
                await NonQueryAsync(connection, "SET DEADLOCK_PRIORITY " + (index == 0 ? "LOW" : "HIGH") + "; BEGIN TRAN; UPDATE " + own + " SET id = id + 1;");
                if (attempts[index] == 1) bothHoldTheirFirstLock.SignalAndWait(TimeSpan.FromSeconds(30));
                await NonQueryAsync(connection, $"UPDATE {other} SET id = id + 1; COMMIT;");
            });
        }

        await Task.WhenAll(Worker(0, first, second), Worker(1, second, first));

        Assert.Equal(2, attempts[0]);
        Assert.Equal(1, attempts[1]);
        await using var verify = setup.CreateCommand();
        verify.CommandText = $"SELECT (SELECT id FROM {first}) * 10 + (SELECT id FROM {second})";
        Assert.Equal(33, Convert.ToInt32(await verify.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task OtherSqlErrorsAreNotRetried()
    {
        var calls = 0;
        await using var connection = new SqlConnection(ConnectionString());
        await connection.OpenAsync();

        var failure = await Assert.ThrowsAsync<SqlException>(() => SqlServerDeadlockRetry.RunAsync(() =>
        {
            calls++;
            return NonQueryAsync(connection, "SELECT * FROM dbo.bp_table_that_does_not_exist");
        }));

        Assert.Equal(208, failure.Number);
        Assert.Equal(1, calls);
    }
}
