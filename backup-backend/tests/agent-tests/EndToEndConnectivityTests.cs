using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Transport;
using BackupPlatform.AgentTests.Support;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.AgentTests;

public sealed class EndToEndConnectivityTests
{
    private static async Task<(FakeBackendClient Client, CancellationTokenSource Cts, Task Run)> StartAsync(TestHubServer server)
    {
        var options = new AgentConnectivityOptions
        {
            HeartbeatInterval = TimeSpan.FromSeconds(5),
            PollInterval = TimeSpan.FromSeconds(5),
            ReconnectBaseDelay = TimeSpan.FromMilliseconds(20),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(200),
            MinimumPollSpacing = TimeSpan.FromSeconds(1),
        };
        var logs = new CaptureLoggerProvider();
        var factory = logs.CreateFactory();
        var backoff = new AgentBackoff(options.ReconnectBaseDelay, options.ReconnectMaxDelay);
        var client = new FakeBackendClient(TimeProvider.System);
        var channel = new SignalRAgentPushChannel(AgentBackendEndpoint.ForLoopbackTesting(server.BaseUri), backoff, TimeProvider.System, factory);
        var service = new AgentConnectivityService(
            new FakeCredentialStore(TestIdentity.Create()), client, channel,
            new AgentSoftwareInfo("1.0.0", "linux", null, null), new NullCapabilityRevisionSource(), options, backoff,
            TimeProvider.System, factory.CreateLogger<AgentConnectivityService>());
        var cts = new CancellationTokenSource();
        var run = service.RunAsync(cts.Token);
        await Wait.UntilAsync(() => client.Polls.Count > 0, "first poll");
        return (client, cts, run);
    }

    [Fact]
    public async Task Push_connected_polls_and_a_hint_wakes_the_loop_early()
    {
        await using var server = await TestHubServer.StartAsync();
        var (client, cts, run) = await StartAsync(server);
        try
        {
            await Wait.UntilAsync(() => client.Heartbeats.Count > 0, "a heartbeat");
            var before = client.Polls.Count;
            await server.SendPollHintAsync();
            await Wait.UntilAsync(() => client.Polls.Count > before, "poll after hint");
        }
        finally
        {
            await cts.CancelAsync();
            await run.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task Server_outage_and_recovery_keep_polling()
    {
        await using var server = await TestHubServer.StartAsync();
        var (client, cts, run) = await StartAsync(server);
        try
        {
            await server.StopAsync();
            var before = client.Polls.Count;
            await Wait.UntilAsync(() => client.Polls.Count > before, "polling during outage");

            await server.RestartAsync();
            var during = client.Polls.Count;
            await Wait.UntilAsync(() => client.Polls.Count > during, "polling after recovery");
            await Wait.UntilAsync(() => client.Heartbeats.Count > 1, "heartbeats after recovery");
        }
        finally
        {
            await cts.CancelAsync();
            await run.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task Graceful_shutdown_closes_the_connection_quickly()
    {
        await using var server = await TestHubServer.StartAsync();
        var (_, cts, run) = await StartAsync(server);
        await Wait.UntilAsync(() => server.State.Connections.Count == 1, "server sees the agent");

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await cts.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5));
        await Wait.UntilAsync(() => server.State.Connections.IsEmpty, "server sees the agent leave");
    }
}
