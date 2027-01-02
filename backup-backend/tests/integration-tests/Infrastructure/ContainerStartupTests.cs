using System.Net.Sockets;
using DotNet.Testcontainers.Containers;

namespace BackupPlatform.IntegrationTests.Infrastructure;

public sealed class ContainerStartupTests
{
    private sealed class FakeContainer(int number) : IAsyncDisposable
    {
        public int Number { get; } = number;
        public bool Disposed { get; private set; }
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }

    private static Exception PortCollision() => new IOException("failed to bind host port 0.0.0.0:32824/tcp: address already in use");

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task SqlServerStartupRetriesOneExitAndKeepsTheCrashOutput(int exits)
    {
        var created = new List<FakeContainer>();
        var output = new List<string>();
        var startup = ContainerStartup.StartSqlServerAsync(
            () => { var container = new FakeContainer(created.Count + 1); created.Add(container); return container; },
            container => exits == 0
                ? Task.FromException(new TimeoutException())
                : container.Number <= exits
                    ? Task.FromException(new ContainerNotRunningException($"sql-{container.Number}", $"stdout {container.Number}", $"stderr {container.Number}", 1, null))
                    : Task.CompletedTask,
            output.Add);

        if (exits == 0)
        {
            await Assert.ThrowsAsync<TimeoutException>(() => startup);
            Assert.True(Assert.Single(created).Disposed);
            Assert.Empty(output);
            return;
        }

        if (exits == 1)
        {
            await using var started = await startup;
            Assert.Same(created[1], started);
            Assert.False(started.Disposed);
        }
        else
        {
            var failure = await Assert.ThrowsAsync<ContainerNotRunningException>(() => startup);
            Assert.Contains("stdout 2", failure.Message, StringComparison.Ordinal);
            Assert.Contains("stderr 2", failure.Message, StringComparison.Ordinal);
            Assert.True(created[1].Disposed);
        }

        var crashOutput = Assert.Single(output);
        Assert.Contains("stdout 1", crashOutput, StringComparison.Ordinal);
        Assert.Contains("stderr 1", crashOutput, StringComparison.Ordinal);
        Assert.Equal(2, created.Count);
        Assert.True(created[0].Disposed);
    }

    [Fact]
    public async Task SqlServerStartupRetriesPortCollisionWithoutConsumingTheExitRetry()
    {
        var created = new List<FakeContainer>();
        var output = new List<string>();

        await using var started = await ContainerStartup.StartSqlServerAsync(
            () => { var container = new FakeContainer(created.Count + 1); created.Add(container); return container; },
            container => container.Number switch
            {
                1 => Task.FromException(PortCollision()),
                2 => Task.FromException(new ContainerNotRunningException("sql-2", "stdout 2", "stderr 2", 1, null)),
                _ => Task.CompletedTask
            },
            output.Add,
            backoff: _ => TimeSpan.Zero);

        Assert.Same(created[2], started);
        Assert.Equal([true, true, false], created.Select(container => container.Disposed));
        var crashOutput = Assert.Single(output);
        Assert.Contains("stdout 2", crashOutput, StringComparison.Ordinal);
        Assert.Contains("stderr 2", crashOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void AStartThatFailsOnAPortCollisionIsRetriedWithAFreshContainerAndTheFailedOnesAreRemoved()
    {
        var created = new List<FakeContainer>();
        var started = new List<int>();

        var result = ContainerStartup.StartWithRetry(
            () => { var container = new FakeContainer(created.Count + 1); created.Add(container); return container; },
            container => { started.Add(container.Number); return container.Number < 3 ? Task.FromException(PortCollision()) : Task.CompletedTask; },
            maxAttempts: 5, backoff: _ => TimeSpan.Zero);

        Assert.Equal(3, result.Number);
        Assert.Equal([1, 2, 3], started);
        Assert.Equal([true, true, false], created.Select(container => container.Disposed));
    }

    [Fact]
    public void AStartThatNeverSucceedsFailsLoudlyWithTheLastErrorAfterTheLimitAndLeavesNothingRunning()
    {
        var created = new List<FakeContainer>();

        var failure = Assert.Throws<InvalidOperationException>(() => ContainerStartup.StartWithRetry(
            () => { var container = new FakeContainer(created.Count + 1); created.Add(container); return container; },
            container => Task.FromException(new SocketException((int)SocketError.AddressAlreadyInUse)),
            maxAttempts: 4, backoff: _ => TimeSpan.Zero));

        Assert.IsType<SocketException>(failure.InnerException);
        Assert.Equal(4, created.Count);
        Assert.All(created, container => Assert.True(container.Disposed));
    }

    [Fact]
    public void TheBackoffGrowsBetweenAttemptsAndIsNotAppliedAfterTheLast()
    {
        var delays = new List<int>();

        Assert.Throws<InvalidOperationException>(() => ContainerStartup.StartWithRetry(
            () => new FakeContainer(0), _ => Task.FromException(PortCollision()), maxAttempts: 3, backoff: attempt => { delays.Add(attempt); return TimeSpan.Zero; }));

        Assert.Equal([1, 2], delays);
    }
}
