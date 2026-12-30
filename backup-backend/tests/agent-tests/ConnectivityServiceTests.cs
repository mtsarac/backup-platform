using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.AgentTests.Support;
using BackupPlatform.Contracts.Agents;
using static BackupPlatform.AgentTests.Support.Failures;

namespace BackupPlatform.AgentTests;

public sealed class ConnectivityServiceTests
{
    private static void AssertRestricted(ConnectivityHarness h, AgentChannelState state) =>
        Assert.Contains(h.Logs.Entries, e => e.Message.Contains($"ChannelState={state} ", StringComparison.Ordinal));

    private static void AssertRecovered(ConnectivityHarness h, AgentChannelState state) =>
        Assert.Contains(h.Logs.Entries, e => e.Message.Contains($"Connectivity recovered from {state}", StringComparison.Ordinal));

    private static void AssertNoHeartbeatFailures(ConnectivityHarness h) =>
        Assert.DoesNotContain(h.Logs.Entries, e => e.Message.Contains("Heartbeat failed", StringComparison.Ordinal));
    private static IReadOnlyList<double> Gaps(IReadOnlyList<DateTimeOffset> times) =>
        times.Zip(times.Skip(1), (a, b) => (b - a).TotalSeconds).ToList();


    [Fact]
    public async Task Missing_identity_fails_startup_with_a_clear_error_and_makes_no_requests()
    {
        await using var h = new ConnectivityHarness();
        h.Store.Identity = null;

        h.Start();
        var error = await Assert.ThrowsAsync<AgentIdentityUnavailableException>(() => h.Run);

        Assert.Contains("Enroll", error.Message, StringComparison.Ordinal);
        Assert.Empty(h.Client.Heartbeats);
        Assert.Empty(h.Channel.ConnectTimes);
    }

    [Fact]
    public async Task Unusable_stored_identity_fails_startup_without_leaking_store_internals()
    {
        await using var h = new ConnectivityHarness();
        h.Store.LoadFailure = new AgentCredentialStoreException("The identity file is not protected.");

        h.Start();
        var error = await Assert.ThrowsAsync<AgentIdentityUnavailableException>(() => h.Run);

        Assert.Contains("not protected", error.Message, StringComparison.Ordinal);
        Assert.IsType<AgentCredentialStoreException>(error.InnerException);
    }


    [Fact]
    public async Task Polling_runs_even_while_the_push_channel_is_connected()
    {
        await using var h = new ConnectivityHarness(random: 0);
        await h.StartAndDrainAsync();

        Assert.Single(h.Client.Polls);

        await h.AdvanceAsync(TimeSpan.FromMinutes(5));

        Assert.Equal(11, h.Client.Polls.Count);
        Assert.Contains(h.Logs.Entries, e => e.Message.Contains("Push channel connected", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Polling_respects_the_configured_interval_and_echoes_the_cursor()
    {
        await using var h = new ConnectivityHarness(random: 0);
        h.Channel.OnConnect = (_, _) => PushFailed();
        await h.StartAndDrainAsync();

        await h.AdvanceAsync(TimeSpan.FromSeconds(170));

        var polls = h.Client.Polls;
        Assert.Equal(6, polls.Count);
        Assert.All(Gaps(polls.Select(p => p.At).ToList()), gap => Assert.Equal(30, gap));
        Assert.Null(polls[0].Cursor);
        Assert.Equal("cursor-1", polls[1].Cursor);
        Assert.Equal("cursor-2", polls[2].Cursor);
    }

    [Fact]
    public async Task Server_requested_poll_delay_lengthens_the_interval()
    {
        await using var h = new ConnectivityHarness(random: 0);
        h.Channel.OnConnect = (_, _) => PushFailed();
        h.Client.OnPoll = (_, _, _) => AgentBackendResult<AgentPollResponse>.Success(new AgentPollResponse { Cursor = "c", NextPollAfterSeconds = 90 });
        await h.StartAndDrainAsync();

        await h.AdvanceAsync(TimeSpan.FromSeconds(89));
        Assert.Single(h.Client.Polls);
        await h.AdvanceAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(2, h.Client.Polls.Count);
        Assert.Equal(TimeSpan.FromSeconds(90), h.Client.Polls[1].At - h.Client.Polls[0].At);
    }

    [Fact]
    public async Task Server_poll_delay_shorter_than_the_configured_interval_does_not_speed_polling_up()
    {
        await using var h = new ConnectivityHarness(random: 0);
        h.Channel.OnConnect = (_, _) => PushFailed();
        h.Client.OnPoll = (_, _, _) => AgentBackendResult<AgentPollResponse>.Success(new AgentPollResponse { Cursor = "c", NextPollAfterSeconds = 5 });
        await h.StartAndDrainAsync();

        await h.AdvanceAsync(TimeSpan.FromSeconds(55));

        Assert.Equal(2, h.Client.Polls.Count);
    }

    [Fact]
    public async Task Rate_limited_poll_waits_at_least_the_retry_after_time()
    {
        await using var h = new ConnectivityHarness(random: 0);
        h.Channel.OnConnect = (_, _) => PushFailed();
        h.Client.OnPoll = (n, _, _) => n == 1
            ? Fail<AgentPollResponse>(AgentBackendFailureKind.RateLimited, TimeSpan.FromSeconds(120))
            : AgentBackendResult<AgentPollResponse>.Success(new AgentPollResponse { Cursor = "c" });
        await h.StartAndDrainAsync();

        await h.AdvanceAsync(TimeSpan.FromSeconds(119));
        Assert.Single(h.Client.Polls);
        Assert.Contains(h.Logs.Entries, e => e.Message.Contains("Poll failed", StringComparison.Ordinal));
        await h.AdvanceAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(2, h.Client.Polls.Count);
        Assert.Equal(TimeSpan.FromSeconds(120), h.Client.Polls[1].At - h.Client.Polls[0].At);
    }

    [Fact]
    public async Task Transient_poll_errors_back_off_but_never_poll_faster_than_the_interval()
    {
        await using var h = new ConnectivityHarness(random: 0.9);
        h.Channel.OnConnect = (_, _) => PushFailed();
        h.Client.OnPoll = (_, _, _) => Fail<AgentPollResponse>(AgentBackendFailureKind.Transient);
        await h.StartAndDrainAsync();

        await h.AdvanceAsync(TimeSpan.FromMinutes(6));

        var polls = h.Client.Polls;
        Assert.InRange(polls.Count, 3, 12);
        Assert.All(Gaps(polls.Select(p => p.At).ToList()), gap => Assert.True(gap >= 30, $"poll gap {gap}s is below the interval"));
    }

    [Fact]
    public async Task Push_reconnection_does_not_stop_polling()
    {
        await using var h = new ConnectivityHarness(random: 0);
        await h.StartAndDrainAsync();
        Assert.Single(h.Client.Polls);

        h.Channel.Listener!.OnReconnecting(null);
        await h.DrainAsync();
        await h.AdvanceAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(2, h.Client.Polls.Count);

        h.Channel.Listener.OnReconnected();
        await h.AdvanceAsync(TimeSpan.FromSeconds(30));
        Assert.True(h.Client.Polls.Count >= 3);
        Assert.Contains(h.Logs.Entries, e => e.Message.Contains("Push channel restored", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Closed_push_channel_is_reconnected_with_backoff()
    {
        await using var h = new ConnectivityHarness();
        await h.StartAndDrainAsync();
        var firstListener = h.Channel.Listener;

        firstListener!.OnClosed(null);
        await h.AdvanceAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(2, h.Channel.ConnectTimes.Count);
        Assert.NotSame(firstListener, h.Channel.Listener);
    }

    [Fact]
    public async Task Poll_hint_triggers_a_poll_subject_to_the_minimum_spacing()
    {
        await using var h = new ConnectivityHarness(random: 0);
        await h.StartAndDrainAsync();
        Assert.Single(h.Client.Polls);

        h.Channel.Listener!.OnPollHint(new AgentPollHint { Reason = "work" });
        await h.AdvanceAsync(TimeSpan.FromMilliseconds(500));
        Assert.Single(h.Client.Polls);

        await h.AdvanceAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(2, h.Client.Polls.Count);

        for (var i = 0; i < 20; i++)
        {
            h.Channel.Listener!.OnPollHint(new AgentPollHint { Reason = "burst" });
        }
        await h.AdvanceAsync(TimeSpan.FromSeconds(10));

        var gaps = Gaps(h.Client.Polls.Select(p => p.At).ToList());
        Assert.Equal(3, h.Client.Polls.Count);
        Assert.All(gaps, gap => Assert.True(gap >= 2, $"poll gap {gap}s is below the minimum spacing"));
    }

    [Fact]
    public async Task Reconnect_delays_grow_exponentially_and_stay_bounded()
    {
        await using var h = new ConnectivityHarness(random: 0.999);
        h.Channel.OnConnect = (_, _) => PushFailed();
        await h.StartAndDrainAsync();

        await h.AdvanceAsync(TimeSpan.FromSeconds(400));

        var gaps = Gaps(h.Channel.ConnectTimes);
        Assert.True(gaps.Count >= 10);
        double[] ceilings = [1, 2, 4, 8, 16, 32, 60];
        for (var i = 0; i < gaps.Count; i++)
        {
            var ceiling = ceilings[Math.Min(i, ceilings.Length - 1)];
            Assert.Equal(TimeSpan.FromMilliseconds(ceiling * 0.999 * 1000).TotalSeconds, gaps[i]);
        }
        Assert.Equal(h.Channel.ConnectTimes.Count - 1, gaps.Count);
    }

    [Fact]
    public async Task Zero_retry_jitter_retries_finite_failures_without_advancing_time()
    {
        await using var h = new ConnectivityHarness(random: 0, retryRandom: 0);
        h.Channel.OnConnect = (attempt, _) => attempt <= 3 ? PushFailed() : AgentPushConnectResult.Connected;
        var startedAt = h.Time.GetUtcNow();

        await h.StartAndDrainAsync();

        Assert.Equal(4, h.Channel.ConnectTimes.Count);
        Assert.All(h.Channel.ConnectTimes, time => Assert.Equal(startedAt, time));
        Assert.Contains(h.Logs.Entries, e => e.Message.Contains("Push channel connected", StringComparison.Ordinal));
        Assert.Single(h.Client.Polls);
    }


    [Fact]
    public async Task Rejected_credential_pauses_everything_until_the_slow_retry_and_reloads_the_identity()
    {
        await using var h = new ConnectivityHarness(random: 0);
        var rotated = TestIdentity.Create(TestIdentity.RotatedSecret, credentialId: Guid.NewGuid());
        h.Channel.OnConnect = (_, identity) => identity.Current.Secret == TestIdentity.RotatedSecret
            ? AgentPushConnectResult.Connected
            : PushFailed(AgentBackendFailureKind.Unauthorized);
        h.Client.OnHeartbeat = (n, identity) => n == 1 || identity.Current.Secret == TestIdentity.RotatedSecret
            ? AgentBackendResult<AgentHeartbeatResponse>.Success(new AgentHeartbeatResponse { HeartbeatIntervalSeconds = 30 })
            : Fail<AgentHeartbeatResponse>(AgentBackendFailureKind.Unauthorized);
        var initial = new CountdownEvent(3);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Gate(CancellationToken token) { if (initial.CurrentCount > 0 && initial.Signal()) release.TrySetResult(); return release.Task.WaitAsync(token); }
        h.Channel.BeforeConnect = (_, _, token) => Gate(token);
        h.Client.BeforeHeartbeat = (_, _, token) => Gate(token);
        h.Client.BeforePoll = (_, _, _, token) => Gate(token);
        h.Start();
        await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Wait.UntilAsync(() => h.Channel.ConnectTimes.Count > 0 && h.Client.Heartbeats.Count > 0 && h.Client.Polls.Count > 0
            && h.Logs.Entries.Any(e => e.Message.Contains("Reason=push channel rejected the credential", StringComparison.Ordinal)),
            "initial probes and push credential rejection");
        AssertRestricted(h, AgentChannelState.Unauthorized);
        var loadsAfterStart = h.Store.LoadCount;
        h.Store.Identity = rotated;

        await h.AdvanceAsync(TimeSpan.FromSeconds(59));
        Assert.Single(h.Channel.ConnectTimes);
        Assert.Single(h.Client.Heartbeats);
        Assert.Single(h.Client.Polls);
        Assert.Equal(loadsAfterStart, h.Store.LoadCount);

        await h.AdvanceAsync(TimeSpan.FromSeconds(5));
        await Wait.UntilAsync(() => h.Store.LoadCount > loadsAfterStart && h.Client.Heartbeats.Count > 1
            && h.Channel.ConnectTimes.Count > 1 && h.Logs.Entries.Any(e => e.Message.Contains("Connectivity recovered from Unauthorized", StringComparison.Ordinal)),
            "identity reload and recovery");

        Assert.True(h.Store.LoadCount > loadsAfterStart);
        Assert.Equal(rotated.Current.CredentialId, h.Client.Heartbeats[^1].CredentialId);
        Assert.Equal(rotated.Current.CredentialId, h.Channel.LastIdentity!.Current.CredentialId);
        AssertRecovered(h, AgentChannelState.Unauthorized);
    }

    [Fact]
    public async Task Credential_that_stays_rejected_is_retried_only_at_the_maximum_delay()
    {
        await using var h = new ConnectivityHarness(random: 0);
        h.Channel.OnConnect = (_, _) => PushFailed(AgentBackendFailureKind.Unauthorized);
        h.Client.OnHeartbeat = (n, _) => n == 1
            ? AgentBackendResult<AgentHeartbeatResponse>.Success(new AgentHeartbeatResponse { HeartbeatIntervalSeconds = 30 })
            : Fail<AgentHeartbeatResponse>(AgentBackendFailureKind.Unauthorized);
        await h.StartAndDrainAsync();

        await h.AdvanceAsync(TimeSpan.FromMinutes(5));

        AssertRestricted(h, AgentChannelState.Unauthorized);
        Assert.Equal(6, h.Channel.ConnectTimes.Count);
        Assert.All(Gaps(h.Channel.ConnectTimes), gap => Assert.Equal(60, gap));
        Assert.All(Gaps(h.Client.Heartbeats.Select(x => x.At).ToList()), gap => Assert.Equal(60, gap));
        Assert.True(h.Store.LoadCount >= 5, "the identity is reloaded before each retry");
    }

    [Fact]
    public async Task Rejected_poll_credential_also_pauses_polling()
    {
        await using var h = new ConnectivityHarness(random: 0);
        h.Channel.OnConnect = (_, _) => PushFailed();
        h.Client.OnPoll = (_, _, _) => Fail<AgentPollResponse>(AgentBackendFailureKind.Unauthorized);
        await h.StartAndDrainAsync();

        await h.AdvanceAsync(TimeSpan.FromSeconds(59));
        AssertRestricted(h, AgentChannelState.Unauthorized);
        Assert.Single(h.Client.Polls);

        await h.AdvanceSecondsAsync(1);
        Assert.Equal(2, h.Client.Polls.Count);
    }

    [Fact]
    public async Task Protocol_incompatibility_stops_all_attempts_and_retries_slowly()
    {
        await using var h = new ConnectivityHarness(random: 0);
        var error = ProtocolError(AgentErrorActions.UpgradeAgent);
        h.Channel.OnConnect = (_, _) => PushFailed(AgentBackendFailureKind.ProtocolIncompatible, error);
        h.Client.OnHeartbeat = (n, _) => n == 1
            ? AgentBackendResult<AgentHeartbeatResponse>.Success(new AgentHeartbeatResponse { HeartbeatIntervalSeconds = 30 })
            : Fail<AgentHeartbeatResponse>(AgentBackendFailureKind.ProtocolIncompatible, error: error);
        await h.StartAndDrainAsync();

        await h.AdvanceAsync(TimeSpan.FromSeconds(59));

        AssertRestricted(h, AgentChannelState.ProtocolIncompatible);
        Assert.Single(h.Channel.ConnectTimes);
        Assert.Single(h.Client.Heartbeats);
        Assert.Contains(AgentErrorActions.UpgradeAgent, h.Logs.AllText, StringComparison.Ordinal);

        await h.AdvanceAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, h.Channel.ConnectTimes.Count);
        Assert.Equal(2, h.Client.Heartbeats.Count);
    }

    [Theory]
    [InlineData("push", "heartbeat", true)]
    [InlineData("push", "heartbeat", false)]
    [InlineData("heartbeat", "push", true)]
    [InlineData("heartbeat", "push", false)]
    [InlineData("poll", "push", true)]
    [InlineData("poll", "push", false)]
    [InlineData("push", "poll", true)]
    [InlineData("push", "poll", false)]
    [InlineData("heartbeat", "poll", true)]
    [InlineData("heartbeat", "poll", false)]
    public async Task Credential_rejection_keeps_all_loops_paused_regardless_of_an_admitted_success(
        string rejector, string successfulOperation, bool rejectionFirst)
    {
        await using var h = new ConnectivityHarness(random: 0);
        h.Channel.OnConnect = (_, _) => rejector == "push"
            ? PushFailed(AgentBackendFailureKind.Unauthorized)
            : AgentPushConnectResult.Connected;
        h.Client.OnHeartbeat = (_, _) => rejector == "heartbeat"
            ? Fail<AgentHeartbeatResponse>(AgentBackendFailureKind.Unauthorized)
            : successfulOperation == "heartbeat"
                ? AgentBackendResult<AgentHeartbeatResponse>.Success(new AgentHeartbeatResponse { HeartbeatIntervalSeconds = 30 })
                : Fail<AgentHeartbeatResponse>(AgentBackendFailureKind.Transient);
        h.Client.OnPoll = (_, _, _) => rejector == "poll"
            ? Fail<AgentPollResponse>(AgentBackendFailureKind.Unauthorized)
            : successfulOperation == "poll"
                ? AgentBackendResult<AgentPollResponse>.Success(new AgentPollResponse())
                : Fail<AgentPollResponse>(AgentBackendFailureKind.Transient);
        var rejectorReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var successReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRejector = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSuccess = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Gate(string operation, CancellationToken token) =>
            operation == rejector
                ? (rejectorReady.TrySetResult(), releaseRejector.Task.WaitAsync(token)).Item2
                : operation == successfulOperation
                    ? (successReady.TrySetResult(), releaseSuccess.Task.WaitAsync(token)).Item2
                    : Task.CompletedTask;
        h.Client.BeforeHeartbeat = (_, _, token) => Gate("heartbeat", token);
        h.Client.BeforePoll = (_, _, _, token) => Gate("poll", token);
        h.Channel.BeforeConnect = (_, _, token) => Gate("push", token);
        h.Start();
        await Task.WhenAll(rejectorReady.Task, successReady.Task).WaitAsync(TimeSpan.FromSeconds(10));
        var restricted = () => h.Logs.Entries.Any(e => e.Message.Contains("ChannelState=Unauthorized ", StringComparison.Ordinal));
        var successCompleted = () => successfulOperation switch
        {
            "heartbeat" => h.Logs.Entries.Any(e => e.Message.Contains("Heartbeat acknowledged:", StringComparison.Ordinal)),
            "poll" => h.Logs.Entries.Any(e => e.Message.Contains("Poll succeeded:", StringComparison.Ordinal)),
            _ => h.Logs.Entries.Any(e => e.Message.Contains("Push channel connected:", StringComparison.Ordinal))
        };
        if (rejectionFirst)
        {
            releaseRejector.SetResult();
            await Wait.UntilAsync(restricted, "credential restriction");
            releaseSuccess.SetResult();
        }
        else
        {
            releaseSuccess.SetResult();
            await Wait.UntilAsync(successCompleted, "successful operation completed");
            releaseRejector.SetResult();
        }
        await Wait.UntilAsync(restricted, "credential restriction");
        await Wait.UntilAsync(successCompleted, "successful operation completed");
        AssertRestricted(h, AgentChannelState.Unauthorized);
        var heartbeats = h.Client.Heartbeats.Count;
        var connects = h.Channel.ConnectTimes.Count;
        var polls = h.Client.Polls.Count;

        await h.AdvanceSecondsAsync(59);

        Assert.Equal(heartbeats, h.Client.Heartbeats.Count);
        Assert.Equal(connects, h.Channel.ConnectTimes.Count);
        Assert.Equal(polls, h.Client.Polls.Count);
        AssertRestricted(h, AgentChannelState.Unauthorized);

        await h.AdvanceSecondsAsync(1);

        var rejectionTimes = rejector switch
        {
            "push" => h.Channel.ConnectTimes,
            "heartbeat" => h.Client.Heartbeats.Select(call => call.At).ToList(),
            _ => h.Client.Polls.Select(call => call.At).ToList(),
        };
        Assert.Equal(2, rejectionTimes.Count);
        Assert.Equal(TimeSpan.FromSeconds(60), rejectionTimes[1] - rejectionTimes[0]);
    }

    [Fact]
    public async Task Every_loop_probes_each_shared_retry_window_when_all_three_reject_the_credential()
    {
        await using var h = new ConnectivityHarness(random: 0);
        h.Channel.OnConnect = (_, _) => PushFailed(AgentBackendFailureKind.Unauthorized);
        h.Client.OnHeartbeat = (_, _) => Fail<AgentHeartbeatResponse>(AgentBackendFailureKind.Unauthorized);
        h.Client.OnPoll = (_, _, _) => Fail<AgentPollResponse>(AgentBackendFailureKind.Unauthorized);

        var ready = new CountdownEvent(3);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Gate(CancellationToken token) { if (ready.CurrentCount > 0 && ready.Signal()) release.TrySetResult(); return release.Task.WaitAsync(token); }
        h.Channel.BeforeConnect = (_, _, token) => Gate(token);
        h.Client.BeforeHeartbeat = (_, _, token) => Gate(token);
        h.Client.BeforePoll = (_, _, _, token) => Gate(token);
        h.Start();
        await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Wait.UntilAsync(() => h.Channel.ConnectTimes.Count > 0 && h.Client.Heartbeats.Count > 0
            && h.Client.Polls.Count > 0 && h.Logs.Entries.Any(e => e.Message.Contains("ChannelState=Unauthorized ", StringComparison.Ordinal)),
            "initial probes and credential restriction");
        await h.DrainAsync();
        await h.AdvanceAsync(TimeSpan.FromMinutes(5));

        AssertRestricted(h, AgentChannelState.Unauthorized);
        Assert.Equal(6, h.Channel.ConnectTimes.Count);
        Assert.Equal(6, h.Client.Heartbeats.Count);
        Assert.True(h.Client.Polls.Count is 5 or 6);
        Assert.All(Gaps(h.Channel.ConnectTimes), gap => Assert.Equal(60, gap));
        Assert.All(Gaps(h.Client.Heartbeats.Select(call => call.At).ToList()), gap => Assert.Equal(60, gap));
        Assert.All(Gaps(h.Client.Polls.Select(call => call.At).ToList()), gap => Assert.Equal(60, gap));
    }

    [Fact]
    public async Task Reconnection_of_an_existing_push_session_cannot_lift_a_newer_credential_restriction()
    {
        await using var h = new ConnectivityHarness(random: 0);
        await h.StartAndDrainAsync();
        h.Client.OnHeartbeat = (_, _) => Fail<AgentHeartbeatResponse>(AgentBackendFailureKind.Unauthorized);
        await h.AdvanceSecondsAsync(30);
        AssertRestricted(h, AgentChannelState.Unauthorized);
        var heartbeats = h.Client.Heartbeats.Count;
        var polls = h.Client.Polls.Count;

        h.Channel.Listener!.OnReconnecting(null);
        await h.DrainAsync();
        h.Channel.Listener.OnReconnected();
        await h.DrainAsync();
        await h.AdvanceSecondsAsync(59);

        AssertRestricted(h, AgentChannelState.Unauthorized);
        Assert.Single(h.Channel.ConnectTimes);
        Assert.Equal(heartbeats, h.Client.Heartbeats.Count);
        Assert.Equal(polls, h.Client.Polls.Count);
    }

    [Fact]
    public async Task Heartbeat_runs_on_its_own_period_whatever_the_channel_does()
    {
        await using var h = new ConnectivityHarness(random: 0.5);
        h.Channel.OnConnect = (_, _) => PushFailed();
        await h.StartAndDrainAsync();

        await h.AdvanceAsync(TimeSpan.FromMinutes(5));

        var beats = h.Client.Heartbeats;
        Assert.InRange(beats.Count, 9, 11);
        Assert.All(Gaps(beats.Select(b => b.At).ToList()), gap => Assert.Equal(31.5, gap));
        Assert.Contains(h.Logs.Entries, e => e.Message.Contains("Heartbeat acknowledged", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Heartbeat_failures_never_make_it_faster()
    {
        await using var h = new ConnectivityHarness(random: 0);
        h.Client.OnHeartbeat = (_, _) => Fail<AgentHeartbeatResponse>(AgentBackendFailureKind.Transient);
        await h.StartAndDrainAsync();

        await h.AdvanceAsync(TimeSpan.FromMinutes(5));

        var gaps = Gaps(h.Client.Heartbeats.Select(b => b.At).ToList());
        Assert.InRange(h.Client.Heartbeats.Count, 10, 11);
        Assert.All(gaps, gap => Assert.Equal(30, gap));
        Assert.Contains(h.Logs.Entries, e => e.Message.Contains("Heartbeat failed", StringComparison.Ordinal));
        Assert.DoesNotContain(h.Logs.Entries, e => e.Message.Contains("Heartbeat acknowledged", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Rate_limited_heartbeat_honours_retry_after()
    {
        await using var h = new ConnectivityHarness(random: 0);
        h.Client.OnHeartbeat = (n, _) => n == 1
            ? Fail<AgentHeartbeatResponse>(AgentBackendFailureKind.RateLimited, TimeSpan.FromSeconds(100))
            : AgentBackendResult<AgentHeartbeatResponse>.Success(new AgentHeartbeatResponse { HeartbeatIntervalSeconds = 30 });
        await h.StartAndDrainAsync();

        await h.AdvanceAsync(TimeSpan.FromSeconds(95));
        Assert.Single(h.Client.Heartbeats);

        await h.AdvanceAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, h.Client.Heartbeats.Count);
        Assert.Equal(TimeSpan.FromSeconds(100), h.Client.Heartbeats[1].At - h.Client.Heartbeats[0].At);
    }

    [Theory]
    [InlineData(10, 10)]
    [InlineData(2, 5)]
    [InlineData(120, 30)]
    [InlineData(0, 30)]
    public async Task Effective_heartbeat_interval_is_the_smaller_of_configured_and_server_advertised(int serverSeconds, int expectedSeconds)
    {
        await using var h = new ConnectivityHarness(random: 0);
        h.Client.OnHeartbeat = (_, _) => AgentBackendResult<AgentHeartbeatResponse>.Success(
            new AgentHeartbeatResponse { HeartbeatIntervalSeconds = serverSeconds, OfflineTimeoutSeconds = serverSeconds * 3 });
        await h.StartAndDrainAsync();

        await h.AdvanceAsync(TimeSpan.FromSeconds(125));

        var beats = h.Client.Heartbeats;
        Assert.All(Gaps(beats.Select(b => b.At).ToList()), gap => Assert.Equal(expectedSeconds, gap));
        Assert.Equal(125 / expectedSeconds + 1, beats.Count);
    }

    [Fact]
    public async Task Server_lowering_the_heartbeat_interval_is_logged_once_and_failures_do_not_speed_it_up_further()
    {
        await using var h = new ConnectivityHarness(random: 0);
        h.Client.OnHeartbeat = (n, _) => n <= 3
            ? AgentBackendResult<AgentHeartbeatResponse>.Success(new AgentHeartbeatResponse { HeartbeatIntervalSeconds = 10 })
            : Fail<AgentHeartbeatResponse>(AgentBackendFailureKind.Transient);
        await h.StartAndDrainAsync();

        await h.AdvanceAsync(TimeSpan.FromSeconds(120));

        Assert.Single(h.Logs.Entries, e => e.Message.Contains("shorter heartbeat interval", StringComparison.Ordinal));
        Assert.All(Gaps(h.Client.Heartbeats.Select(b => b.At).ToList()), gap => Assert.Equal(10, gap));
    }

    [Fact]
    public async Task Heartbeat_request_reports_version_platform_runtime_and_capability_revision()
    {
        await using var h = new ConnectivityHarness(random: 0);
        await h.StartAndDrainAsync();
        h.Capabilities.Revision = "rev-7";

        await h.AdvanceAsync(TimeSpan.FromSeconds(31));

        var first = h.Client.Heartbeats[0].Request;
        Assert.Equal("1.2.3", first.AgentVersion);
        Assert.Equal(AgentPlatformNames.Linux, first.Platform);
        Assert.Null(first.CapabilityRevision);
        Assert.Equal("Test OS", first.Runtime?.OsDescription);
        Assert.Equal("10.0.0", first.Runtime?.RuntimeVersion);
        Assert.Equal("rev-7", h.Client.Heartbeats[1].Request.CapabilityRevision);
    }


    private static AgentBackendResult<AgentHeartbeatResponse> Acknowledged(bool capabilitySyncRequested) =>
        AgentBackendResult<AgentHeartbeatResponse>.Success(new AgentHeartbeatResponse
        {
            ServerTime = DateTimeOffset.UnixEpoch,
            HeartbeatIntervalSeconds = 30,
            OfflineTimeoutSeconds = 90,
            CapabilitySyncRequested = capabilitySyncRequested
        });

    [Fact]
    public async Task Heartbeats_that_do_not_request_a_capability_sync_never_trigger_one()
    {
        await using var h = new ConnectivityHarness(random: 0);
        h.Capabilities.Revision = "rev-7";
        await h.StartAndDrainAsync();

        await h.AdvanceAsync(TimeSpan.FromSeconds(125));

        Assert.True(h.Client.Heartbeats.Count >= 4);
        Assert.Equal(0, h.Capabilities.SyncCount);
    }

    [Fact]
    public async Task A_heartbeat_answer_requesting_a_capability_sync_triggers_exactly_one_sync_with_the_current_identity()
    {
        await using var h = new ConnectivityHarness(random: 0);
        h.Capabilities.Revision = "rev-7";
        AgentLocalIdentity? syncedWith = null;
        h.Capabilities.OnSync = (identity, _) =>
        {
            syncedWith = identity;
            return Task.FromResult(true);
        };
        h.Client.OnHeartbeat = (n, _) => Acknowledged(capabilitySyncRequested: n == 2);
        await h.StartAndDrainAsync();

        await h.AdvanceAsync(TimeSpan.FromSeconds(125));

        Assert.True(h.Client.Heartbeats.Count >= 4);
        Assert.Equal(1, h.Capabilities.SyncCount);
        Assert.Equal(h.Store.Identity!.Current.CredentialId, syncedWith!.Current.CredentialId);
        Assert.Contains(h.Logs.Entries, e => e.Message.Contains("Capability sync completed", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_failing_capability_sync_is_logged_and_never_stops_or_delays_heartbeats(bool throws)
    {
        await using var h = new ConnectivityHarness(random: 0);
        h.Capabilities.Revision = "rev-7";
        h.Capabilities.OnSync = (_, _) => throws ? throw new InvalidOperationException("sync exploded") : Task.FromResult(false);
        h.Client.OnHeartbeat = (_, _) => Acknowledged(capabilitySyncRequested: true);
        await h.StartAndDrainAsync();

        await h.AdvanceAsync(TimeSpan.FromSeconds(125));

        Assert.True(h.Client.Heartbeats.Count >= 4);
        Assert.Equal(h.Client.Heartbeats.Count, h.Capabilities.SyncCount);
        Assert.All(Gaps(h.Client.Heartbeats.Select(b => b.At).ToList()), gap => Assert.Equal(30, gap));
        AssertNoHeartbeatFailures(h);
        Assert.Contains(h.Logs.Entries, e => e.Level >= Microsoft.Extensions.Logging.LogLevel.Warning
            && (e.Message.Contains("Capability sync did not complete", StringComparison.Ordinal) || e.Message.Contains("capability sync", StringComparison.Ordinal)));
        Assert.DoesNotContain(TestIdentity.Secret, h.Logs.AllText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_slow_capability_sync_neither_delays_heartbeats_nor_runs_twice_at_once()
    {
        await using var h = new ConnectivityHarness(random: 0);
        h.Capabilities.Revision = "rev-7";
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Capabilities.OnSync = (_, _) => release.Task;
        h.Client.OnHeartbeat = (_, _) => Acknowledged(capabilitySyncRequested: true);
        await h.StartAndDrainAsync();

        await h.AdvanceAsync(TimeSpan.FromSeconds(95));

        Assert.True(h.Client.Heartbeats.Count >= 3);
        Assert.Equal(1, h.Capabilities.SyncCount);
        Assert.All(Gaps(h.Client.Heartbeats.Select(b => b.At).ToList()), gap => Assert.Equal(30, gap));

        release.SetResult(true);
        await h.AdvanceAsync(TimeSpan.FromSeconds(31));

        Assert.Equal(2, h.Capabilities.SyncCount);
    }

    [Fact]
    public async Task Shutdown_cancels_a_capability_sync_that_is_still_running()
    {
        await using var h = new ConnectivityHarness(random: 0);
        h.Capabilities.Revision = "rev-7";
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Capabilities.OnSync = async (_, token) =>
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            catch (OperationCanceledException)
            {
                cancelled.SetResult();
                throw;
            }
            return true;
        };
        h.Client.OnHeartbeat = (_, _) => Acknowledged(capabilitySyncRequested: true);
        await h.StartAndDrainAsync();
        Assert.Equal(1, h.Capabilities.SyncCount);

        await h.StopAsync();

        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }


    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancellation_stops_every_loop_and_the_channel_without_further_requests(bool pushWorks)
    {
        await using var h = new ConnectivityHarness(random: 0.5);
        h.Channel.OnConnect = (_, _) => pushWorks ? AgentPushConnectResult.Connected : PushFailed();
        await h.StartAndDrainAsync();
        await h.AdvanceAsync(TimeSpan.FromSeconds(45));

        var started = System.Diagnostics.Stopwatch.StartNew();
        await h.StopAsync();

        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Contains(h.Logs.Entries, e => e.Message.Contains("Agent connectivity stopped", StringComparison.Ordinal));
        Assert.True(h.Channel.StopCount >= 1);
        var heartbeats = h.Client.Heartbeats.Count;
        var polls = h.Client.Polls.Count;
        var connects = h.Channel.ConnectTimes.Count;

        await h.AdvanceAsync(TimeSpan.FromMinutes(10));

        Assert.Equal(heartbeats, h.Client.Heartbeats.Count);
        Assert.Equal(polls, h.Client.Polls.Count);
        Assert.Equal(connects, h.Channel.ConnectTimes.Count);
    }

    [Fact]
    public async Task Unexpected_transport_exceptions_become_transient_failures_instead_of_ending_the_service()
    {
        await using var h = new ConnectivityHarness(random: 0.5);
        h.Channel.OnConnect = (n, _) => n == 1 ? throw new InvalidOperationException("boom") : AgentPushConnectResult.Connected;
        await h.StartAndDrainAsync();

        await h.AdvanceAsync(TimeSpan.FromSeconds(3));

        Assert.False(h.Run.IsCompleted);
        Assert.Contains(h.Logs.Entries, e => e.Message.Contains("Push channel connected", StringComparison.Ordinal));
        Assert.Equal(2, h.Channel.ConnectTimes.Count);
    }
}
