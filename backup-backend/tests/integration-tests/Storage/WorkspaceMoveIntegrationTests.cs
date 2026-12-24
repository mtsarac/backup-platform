using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Storage;
using BackupPlatform.Application.Storage;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class WorkspaceMoveIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>, IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bp-move-" + Guid.NewGuid().ToString("N"));


    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            foreach (var directory in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories))
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed record Scenario(AgentWorld World, TenantSetup Tenant, StorageAreaEntry Source, StorageAreaEntry Target)
    {
        public TenantId Workspace => Tenant.Tenant.Id;
        public string SourcePath => Path.Combine(Source.RootDirectory, "tenants", Workspace.Value.ToString("N"));
        public string TargetPath => Path.Combine(Target.RootDirectory, "tenants", Workspace.Value.ToString("N"));
    }

    private static Dictionary<string, string?> Configuration() => new()
    {
        ["Backups:Storage:Central:AllTenants"] = "true",
        ["Storage:Move:WorkerEnabled"] = "false",
        ["Storage:Areas:CatalogRefreshSeconds"] = "1"
    };

    private async Task<StorageAreaEntry> AddAreaAsync(string root, long? reservedFreeBytes = 0)
    {
        Directory.CreateDirectory(root);
        await using var context = fixture.CreatePlatformContext();
        var area = new StorageArea(Guid.NewGuid(), "Area " + Guid.NewGuid().ToString("N")[..8], root,
            PhysicalVolumeIdentity.For(root), reservedFreeBytes, enabled: true, mountCheckRequired: false, mountSource: null, DateTimeOffset.UtcNow);
        context.StorageAreas.Add(area);
        await context.SaveChangesAsync();
        return area.ToEntry();
    }

    private async Task<Scenario> CreateAsync()
    {
        Directory.CreateDirectory(_root);
        var world = await AgentWorld.CreateAsync(fixture, configuration: Configuration());
        var source = await AddAreaAsync(Path.Combine(_root, "source"));
        var catalog = world.Factory.Services.GetRequiredService<StorageAreaCatalog>();
        await catalog.RefreshAsync(CancellationToken.None);
        var tenant = await world.CreateTenantAsync();
        await using (var context = fixture.CreatePlatformContext())
        {
            context.WorkspaceStorageBindings.Add(new WorkspaceStorageBinding(tenant.Tenant.Id, source.Id, DateTimeOffset.UtcNow));
            await context.SaveChangesAsync();
        }
        var target = await AddAreaAsync(Path.Combine(_root, "target"));
        await catalog.RefreshAsync(CancellationToken.None);
        return new Scenario(world, tenant, source, target);
    }

    private static void WriteWorkspace(string path)
    {
        Directory.CreateDirectory(Path.Combine(path, "nested"));
        File.WriteAllBytes(Path.Combine(path, "artifact-one.bpe"), Enumerable.Range(0, 4096).Select(index => (byte)(index % 251)).ToArray());
        File.WriteAllText(Path.Combine(path, "nested", "artifact-two.bpe"), "second artifact");
        File.WriteAllBytes(Path.Combine(path, "empty.bpe"), []);
    }


    private async Task<WorkspaceMove> MoveAsync(Guid moveId)
    {
        await using var context = fixture.CreatePlatformContext();
        return await context.WorkspaceMoves.AsNoTracking().SingleAsync(move => move.Id == moveId);
    }

    private async Task<Guid> BindingAsync(TenantId workspace)
    {
        await using var context = fixture.CreatePlatformContext();
        return (await context.WorkspaceStorageBindings.AsNoTracking().SingleAsync(binding => binding.TenantId == workspace)).StorageAreaId;
    }

    private static async Task RunToEndAsync(WorkspaceMoveEngine engine, Guid moveId)
    {
        for (var step = 0; step < 10; step++)
        {
            if (!await engine.ProcessAsync(moveId, CancellationToken.None)) return;
        }
    }

    [Fact]
    public async Task start_needs_confirmation_refuses_mount_access_and_a_second_move()
    {
        var scenario = await CreateAsync();
        await using var world = scenario.World;
        WriteWorkspace(scenario.SourcePath);
        using var scope = world.Factory.Services.CreateScope();
        var engine = scope.ServiceProvider.GetRequiredService<WorkspaceMoveEngine>();
        var gate = scope.ServiceProvider.GetRequiredService<IWorkspaceOperationGate>();

        var unconfirmed = await engine.StartAsync(scenario.Workspace, scenario.Target.Id, scenario.Tenant.Account.UserId, false, CancellationToken.None);
        Assert.Equal(WorkspaceMoveCodes.MaintenanceNotConfirmed, unconfirmed.Code);

        await gate.EnableMountAccessAsync(scenario.Workspace, CancellationToken.None);
        var mounted = await engine.StartAsync(scenario.Workspace, scenario.Target.Id, scenario.Tenant.Account.UserId, true, CancellationToken.None);
        Assert.Equal(WorkspaceMoveCodes.MountAccessActive, mounted.Code);
        await gate.DisableMountAccessAsync(scenario.Workspace, CancellationToken.None);

        var started = await engine.StartAsync(scenario.Workspace, scenario.Target.Id, scenario.Tenant.Account.UserId, true, CancellationToken.None);
        Assert.True(started.Outcome == WorkspaceMoveOutcome.Started, started.Code);
        var second = await engine.StartAsync(scenario.Workspace, scenario.Target.Id, scenario.Tenant.Account.UserId, true, CancellationToken.None);
        Assert.Equal(WorkspaceMoveCodes.MoveInProgress, second.Code);

        await gate.ReleaseAsync(scenario.Workspace, CancellationToken.None);
    }

    [Fact]
    public async Task a_target_without_allocatable_space_is_refused_and_the_binding_stays()
    {
        var scenario = await CreateAsync();
        await using var world = scenario.World;
        WriteWorkspace(scenario.SourcePath);
        using var scope = world.Factory.Services.CreateScope();
        var catalog = scope.ServiceProvider.GetRequiredService<StorageAreaCatalog>();
        await ReserveFreeBytesAsync(scenario.Target.Id, new DriveInfo(scenario.Target.RootDirectory).TotalSize);
        await catalog.RefreshAsync(CancellationToken.None);
        var engine = scope.ServiceProvider.GetRequiredService<WorkspaceMoveEngine>();

        var result = await engine.StartAsync(scenario.Workspace, scenario.Target.Id, scenario.Tenant.Account.UserId, true, CancellationToken.None);

        Assert.Equal(WorkspaceMoveCodes.InsufficientSpace, result.Code);
        Assert.Equal(scenario.Source.Id, await BindingAsync(scenario.Workspace));
        await using var context = fixture.CreatePlatformContext();
        Assert.False(await context.WorkspaceMoves.AnyAsync(move => move.TenantId == scenario.Workspace));
        await ReserveFreeBytesAsync(scenario.Target.Id, 0);
    }

    private async Task ReserveFreeBytesAsync(Guid areaId, long bytes)
    {
        await using var context = fixture.CreatePlatformContext();
        await context.StorageAreas.Where(area => area.Id == areaId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(area => area.ReservedFreeBytes, (long?)bytes));
    }

    [Fact]
    public async Task a_move_copies_every_file_verifies_switches_the_binding_and_removes_the_source()
    {
        var scenario = await CreateAsync();
        await using var world = scenario.World;
        WriteWorkspace(scenario.SourcePath);
        var expected = Directory.EnumerateFiles(scenario.SourcePath, "*", SearchOption.AllDirectories)
            .ToDictionary(file => Path.GetRelativePath(scenario.SourcePath, file), file => File.ReadAllBytes(file));
        using var scope = world.Factory.Services.CreateScope();
        var engine = scope.ServiceProvider.GetRequiredService<WorkspaceMoveEngine>();
        var catalog = scope.ServiceProvider.GetRequiredService<StorageAreaCatalog>();

        var started = await engine.StartAsync(scenario.Workspace, scenario.Target.Id, scenario.Tenant.Account.UserId, true, CancellationToken.None);
        await RunToEndAsync(engine, started.MoveId);

        var move = await MoveAsync(started.MoveId);
        Assert.Equal(WorkspaceMoveState.Completed, move.State);
        Assert.Equal(WorkspaceMoveCleanupState.Done, move.CleanupState);
        Assert.Equal(move.TotalBytes, move.CopiedBytes);
        Assert.Equal(move.TotalBytes, move.VerifiedBytes);
        Assert.Equal(scenario.Target.Id, await BindingAsync(scenario.Workspace));
        Assert.True(catalog.TryGetAreaForWorkspace(scenario.Workspace.Value, out var resolved));
        Assert.Equal(scenario.Target.Id, resolved.Id);
        Assert.False(Directory.Exists(scenario.SourcePath));
        Assert.True(Directory.Exists(scenario.TargetPath));
        foreach (var (relative, bytes) in expected)
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(scenario.TargetPath, relative)));
    }

    [Fact]
    public async Task a_corrupted_staged_file_fails_before_commit_and_keeps_the_source()
    {
        var scenario = await CreateAsync();
        await using var world = scenario.World;
        WriteWorkspace(scenario.SourcePath);
        using var scope = world.Factory.Services.CreateScope();
        var engine = scope.ServiceProvider.GetRequiredService<WorkspaceMoveEngine>();
        var gate = scope.ServiceProvider.GetRequiredService<IWorkspaceOperationGate>();

        var started = await engine.StartAsync(scenario.Workspace, scenario.Target.Id, scenario.Tenant.Account.UserId, true, CancellationToken.None);
        Assert.True(await engine.ProcessAsync(started.MoveId, CancellationToken.None), (await MoveAsync(started.MoveId)).LastError);
        Assert.True(await engine.ProcessAsync(started.MoveId, CancellationToken.None), (await MoveAsync(started.MoveId)).LastError);

        var staging = Path.Combine(scenario.Target.RootDirectory, (await MoveAsync(started.MoveId)).StagingIdentity);
        var corrupted = Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories).First(file => new FileInfo(file).Length > 0);
        var bytes = File.ReadAllBytes(corrupted);
        bytes[0] ^= 0xFF;
        File.WriteAllBytes(corrupted, bytes);

        Assert.False(await engine.ProcessAsync(started.MoveId, CancellationToken.None));

        var move = await MoveAsync(started.MoveId);
        Assert.Equal(WorkspaceMoveState.Failed, move.State);
        Assert.Equal(WorkspaceMoveCleanupState.Done, move.CleanupState);
        Assert.Equal(WorkspaceMoveCodes.VerificationFailed, move.LastError);
        Assert.Equal(scenario.Source.Id, await BindingAsync(scenario.Workspace));
        Assert.True(File.Exists(Path.Combine(scenario.SourcePath, "artifact-one.bpe")));
        Assert.False(Directory.Exists(staging));
        Assert.False(Directory.Exists(scenario.TargetPath));
        Assert.False(gate.IsFenced(scenario.Workspace.Value));
        await using var context = fixture.CreatePlatformContext();
        var audit = await context.AuditEvents.AsNoTracking().SingleAsync(item => item.Action == "storage_move.failed"
            && item.TargetId == started.MoveId.ToString("D"));
        Assert.Equal((UserId.System, BackupPlatform.Domain.Audit.AuditActorKind.System, "workspace_move"),
            (audit.ActorUserId, audit.ActorKind, audit.TargetType));
        using var details = System.Text.Json.JsonDocument.Parse(audit.DetailsJson);
        Assert.Equal(WorkspaceMoveCodes.VerificationFailed, details.RootElement.GetProperty("outcome").GetString());
        Assert.DoesNotContain(_root, audit.DetailsJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task an_interrupted_move_resumes_at_each_phase_and_a_committed_move_serves_the_target()
    {
        var scenario = await CreateAsync();
        await using var world = scenario.World;
        WriteWorkspace(scenario.SourcePath);
        using var scope = world.Factory.Services.CreateScope();
        var engine = scope.ServiceProvider.GetRequiredService<WorkspaceMoveEngine>();
        var gate = scope.ServiceProvider.GetRequiredService<IWorkspaceOperationGate>();

        var started = await engine.StartAsync(scenario.Workspace, scenario.Target.Id, scenario.Tenant.Account.UserId, true, CancellationToken.None);
        Assert.Equal(WorkspaceMoveState.Pending, (await MoveAsync(started.MoveId)).State);

        Assert.True(await engine.ProcessAsync(started.MoveId, CancellationToken.None));
        Assert.Equal(WorkspaceMoveState.Copying, (await MoveAsync(started.MoveId)).State);
        Assert.Equal(scenario.Source.Id, await BindingAsync(scenario.Workspace));

        Assert.True(await engine.ProcessAsync(started.MoveId, CancellationToken.None));
        Assert.Equal(WorkspaceMoveState.Verifying, (await MoveAsync(started.MoveId)).State);
        Assert.Equal(scenario.Source.Id, await BindingAsync(scenario.Workspace));

        Assert.True(await engine.ProcessAsync(started.MoveId, CancellationToken.None));
        Assert.Equal(WorkspaceMoveState.Committing, (await MoveAsync(started.MoveId)).State);
        Assert.True(Directory.Exists(scenario.TargetPath));

        Assert.True(await engine.ProcessAsync(started.MoveId, CancellationToken.None));
        var committed = await MoveAsync(started.MoveId);
        Assert.Equal(WorkspaceMoveState.Cleaning, committed.State);
        Assert.Equal(WorkspaceMoveCleanupState.Pending, committed.CleanupState);
        Assert.Equal(scenario.Target.Id, await BindingAsync(scenario.Workspace));
        Assert.False(gate.IsFenced(scenario.Workspace.Value));
        Assert.True(Directory.Exists(scenario.SourcePath));

        Assert.True(await engine.ProcessAsync(started.MoveId, CancellationToken.None));
        Assert.Equal(WorkspaceMoveState.Completed, (await MoveAsync(started.MoveId)).State);
        Assert.False(Directory.Exists(scenario.SourcePath));
        Assert.True(Directory.Exists(scenario.TargetPath));
    }

    [Fact]
    public async Task a_cleanup_failure_is_visible_and_is_retried()
    {
        var scenario = await CreateAsync();
        await using var world = scenario.World;
        WriteWorkspace(scenario.SourcePath);
        var locked = Path.Combine(scenario.SourcePath, "locked");
        Directory.CreateDirectory(locked);
        await File.WriteAllTextAsync(Path.Combine(locked, "held.bpe"), "held");
        using var scope = world.Factory.Services.CreateScope();
        var engine = scope.ServiceProvider.GetRequiredService<WorkspaceMoveEngine>();

        var started = await engine.StartAsync(scenario.Workspace, scenario.Target.Id, scenario.Tenant.Account.UserId, true, CancellationToken.None);
        for (var step = 0; step < 4; step++) Assert.True(await engine.ProcessAsync(started.MoveId, CancellationToken.None));

        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        Assert.False(await engine.ProcessAsync(started.MoveId, CancellationToken.None));

        var failed = await MoveAsync(started.MoveId);
        Assert.Equal(WorkspaceMoveState.Cleaning, failed.State);
        Assert.Equal(WorkspaceMoveCleanupState.Failed, failed.CleanupState);
        Assert.Equal(WorkspaceMoveCodes.CleanupFailed, failed.LastError);
        Assert.Equal(scenario.Target.Id, await BindingAsync(scenario.Workspace));
        Assert.True(Directory.Exists(scenario.SourcePath));

        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Assert.Equal(WorkspaceMoveRetryOutcome.Retried, await engine.RetryCleanupAsync(started.MoveId, UserId.System, CancellationToken.None));
        Assert.True(await engine.ProcessAsync(started.MoveId, CancellationToken.None));

        var completed = await MoveAsync(started.MoveId);
        Assert.Equal(WorkspaceMoveState.Completed, completed.State);
        Assert.Equal(WorkspaceMoveCleanupState.Done, completed.CleanupState);
        Assert.False(Directory.Exists(scenario.SourcePath));
        await using var context = fixture.CreatePlatformContext();
        Assert.True(await context.AuditEvents.AnyAsync(audit => audit.Action == "storage_move.cleanup_failed"
            && audit.ActorKind == BackupPlatform.Domain.Audit.AuditActorKind.System));
        Assert.True(await context.AuditEvents.AnyAsync(audit => audit.Action == "storage_move.cleanup_retried"));
    }

    [Fact]
    public async Task both_areas_are_protected_from_deletion_and_retargeting_while_a_move_is_pending()
    {
        var scenario = await CreateAsync();
        await using var world = scenario.World;
        WriteWorkspace(scenario.SourcePath);
        using var scope = world.Factory.Services.CreateScope();
        var engine = scope.ServiceProvider.GetRequiredService<WorkspaceMoveEngine>();
        var administration = scope.ServiceProvider.GetRequiredService<StorageAreaAdministrationService>();
        var gate = scope.ServiceProvider.GetRequiredService<IWorkspaceOperationGate>();

        var started = await engine.StartAsync(scenario.Workspace, scenario.Target.Id, scenario.Tenant.Account.UserId, true, CancellationToken.None);
        Assert.True(started.Outcome == WorkspaceMoveOutcome.Started, started.Code);

        Directory.CreateDirectory(Path.Combine(_root, "elsewhere"));
        var deleted = await administration.DeleteAsync(scenario.Target.Id, scenario.Tenant.Account.UserId, CancellationToken.None);
        Assert.Equal(StorageAreaOutcome.AreaHasPendingMove, deleted.Outcome);
        var retargeted = await administration.UpdateAsync(scenario.Target.Id,
            new StorageAreaEdit(null, Path.Combine(_root, "elsewhere"), null, null, false, false, null, null),
            scenario.Tenant.Account.UserId, CancellationToken.None);
        Assert.Equal(StorageAreaOutcome.AreaHasPendingMove, retargeted.Outcome);

        await gate.ReleaseAsync(scenario.Workspace, CancellationToken.None);
    }
}
