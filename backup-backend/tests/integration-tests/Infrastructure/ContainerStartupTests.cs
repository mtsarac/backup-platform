using System.Net.Sockets;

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
