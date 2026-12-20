using System.Net;
using BackupPlatform.Application.Storage;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class WorkspaceFenceIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static async Task RecordFenceAsync(PostgreSqlFixture fixture, Guid workspaceId)
    {
        await using var database = fixture.CreatePlatformContext();
        database.WorkspaceFences.Add(new WorkspaceFence(new TenantId(workspaceId), DateTimeOffset.UtcNow));
        await database.SaveChangesAsync();
    }

    private static string ErrorCode(HttpResponseMessage response) =>
        AgentWorld.ReadJson(response).GetProperty("error").GetString()!;

    [Fact]
    public async Task fenced_workspace_refuses_agent_poll_and_other_workspace_still_polls()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        await using var other = await BackupApiScenario.CreateAsync(fixture);

        await RecordFenceAsync(fixture, scenario.Setup.Tenant.Id.Value);

        using var refused = await scenario.World.PollAsync(scenario.Agent);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(WorkspaceFenceRefusal.StorageMoving, ErrorCode(refused));

        using var unaffected = await other.World.PollAsync(other.Agent);
        Assert.Equal(HttpStatusCode.OK, unaffected.StatusCode);
    }

    [Fact]
    public async Task second_fence_acquisition_is_refused_and_release_restores_poll()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var gate = scenario.World.Factory.Services.GetRequiredService<IWorkspaceOperationGate>();
        var workspace = scenario.Setup.Tenant.Id;

        Assert.Equal(WorkspaceFenceOutcome.Acquired, await gate.AcquireAsync(workspace, CancellationToken.None));
        Assert.Equal(WorkspaceFenceOutcome.AlreadyFenced, await gate.AcquireAsync(workspace, CancellationToken.None));

        using (var refused = await scenario.World.PollAsync(scenario.Agent))
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);

        await gate.ReleaseAsync(workspace, CancellationToken.None);

        using var restored = await scenario.World.PollAsync(scenario.Agent);
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
    }

    [Fact]
    public async Task drain_timeout_releases_the_fence_and_reports_busy()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture,
            new Dictionary<string, string?> { ["Storage:Move:DrainTimeoutSeconds"] = "1" });
        var gate = scenario.World.Factory.Services.GetRequiredService<IWorkspaceOperationGate>();
        var workspace = scenario.Setup.Tenant.Id;

        var operation = await gate.TryEnterAsync(workspace, CancellationToken.None);
        Assert.NotNull(operation);

        Assert.Equal(WorkspaceFenceOutcome.Busy, await gate.AcquireAsync(workspace, CancellationToken.None));
        Assert.False(gate.IsFenced(workspace.Value));

        await operation!.DisposeAsync();
        Assert.Equal(WorkspaceFenceOutcome.Acquired, await gate.AcquireAsync(workspace, CancellationToken.None));
        await gate.ReleaseAsync(workspace, CancellationToken.None);
    }

    [Fact]
    public async Task mount_access_blocks_the_fence_until_disabled_and_drained()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var gate = scenario.World.Factory.Services.GetRequiredService<IWorkspaceOperationGate>();
        var workspace = scenario.Setup.Tenant.Id;

        await gate.EnableMountAccessAsync(workspace, CancellationToken.None);
        Assert.Equal(WorkspaceFenceOutcome.MountAccessActive, await gate.AcquireAsync(workspace, CancellationToken.None));

        var mountAccess = await gate.TryEnterMountAccessAsync(workspace, CancellationToken.None);
        Assert.NotNull(mountAccess);
        await gate.DisableMountAccessAsync(workspace, CancellationToken.None);

        Assert.Equal(WorkspaceFenceOutcome.MountAccessActive, await gate.AcquireAsync(workspace, CancellationToken.None));
        await mountAccess!.DisposeAsync();

        Assert.Equal(WorkspaceFenceOutcome.Acquired, await gate.AcquireAsync(workspace, CancellationToken.None));
        await gate.ReleaseAsync(workspace, CancellationToken.None);
    }

    [Fact]
    public async Task restart_restores_a_recorded_fence_before_serving_poll()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        await RecordFenceAsync(fixture, scenario.Setup.Tenant.Id.Value);

        await using var restarted = await AgentWorld.CreateAsync(fixture);
        using (var refused = await restarted.PollAsync(scenario.Agent))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal(WorkspaceFenceRefusal.StorageMoving, ErrorCode(refused));
        }

        await restarted.Factory.Services.GetRequiredService<IWorkspaceOperationGate>()
            .ReleaseAsync(scenario.Setup.Tenant.Id, CancellationToken.None);

        using var restored = await restarted.PollAsync(scenario.Agent);
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
    }

    [Fact]
    public async Task fenced_attempt_dispatch_is_refused_until_the_fence_is_released()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync();
        await scenario.StartRunAsync(job);
        var claim = await scenario.ClaimAsync();

        await RecordFenceAsync(fixture, scenario.Setup.Tenant.Id.Value);

        using (var refused = await scenario.StartAttemptRawAsync(claim))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal(WorkspaceFenceRefusal.StorageMoving, ErrorCode(refused));
        }

        await using (var database = fixture.CreatePlatformContext())
        {
            database.WorkspaceFences.RemoveRange(database.WorkspaceFences);
            await database.SaveChangesAsync();
        }

        using var started = await scenario.StartAttemptRawAsync(claim);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
    }
}
