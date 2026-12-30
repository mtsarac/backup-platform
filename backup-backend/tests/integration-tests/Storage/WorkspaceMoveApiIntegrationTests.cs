using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BackupPlatform.Api.Storage;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Storage;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.IntegrationTests.ManagedService;
using BackupPlatform.IntegrationTests.Quota;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static BackupPlatform.IntegrationTests.ManagedService.ManagedServiceTestSupport;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class WorkspaceMoveApiIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>, IDisposable
{
    private const string MovesPath = "/api/platform/storage/moves";
    private const string AreasPath = "/api/platform/storage/areas";
    private readonly string _root = Directory.CreateDirectory(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "bp-tests",
        "bp-move-api-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var directory in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories))
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Delete(_root, recursive: true);
    }

    private sealed record Area(Guid Id, string Root);

    private sealed record Scenario(AgentWorld World, BrowserSession Admin, Account AdminAccount, TenantSetup Tenant, Area Source, Area Target) : IAsyncDisposable
    {
        public Guid WorkspaceId => Tenant.Tenant.Id.Value;
        public string SourcePath => Path.Combine(Source.Root, "tenants", WorkspaceId.ToString("N"));
        public string TargetPath => Path.Combine(Target.Root, "tenants", WorkspaceId.ToString("N"));

        public async ValueTask DisposeAsync() => await World.DisposeAsync();
    }

    private Dictionary<string, string?> Configuration(bool workerEnabled)
    {
        var mountInfoFile = Path.Combine(_root, "test-mountinfo");
        File.WriteAllLines(mountInfoFile,
        [
            "21 1 0:21 / / rw,relatime - overlay overlay rw",
            $"33 21 8:16 / {_root} rw,relatime - ext4 /dev/sdb1 rw"
        ]);
        return new()
        {
            ["Storage:Move:WorkerEnabled"] = workerEnabled ? "true" : "false",
            ["Storage:Move:PollSeconds"] = "1",
            ["Storage:Areas:CatalogRefreshSeconds"] = "1",
            ["Storage:Areas:MountInfoPath"] = mountInfoFile
        };
    }

    private async Task<Area> CreateAreaAsync(BrowserSession admin, string name)
    {
        var root = Path.Combine(_root, name);
        Directory.CreateDirectory(root);
        var reply = await CallAsync(admin, HttpMethod.Post, AreasPath,
            new { name = name + " " + Guid.NewGuid().ToString("N")[..8], rootDirectory = root, reservedFreeBytes = 0L });
        Assert.Equal(HttpStatusCode.Created, reply.Status);
        return new Area(reply.Json.GetProperty("id").GetGuid(), reply.Json.GetProperty("rootDirectory").GetString()!);
    }

    private async Task BindAsync(AgentWorld world, Guid areaId, Guid workspaceId)
    {
        await using (var context = fixture.CreatePlatformContext())
        {
            context.WorkspaceStorageBindings.Add(new WorkspaceStorageBinding(new TenantId(workspaceId), areaId, DateTimeOffset.UtcNow));
            await context.SaveChangesAsync();
        }
        await world.Factory.Services.GetRequiredService<StorageAreaCatalog>().RefreshAsync(CancellationToken.None);
    }

    private async Task<Scenario> CreateAsync(bool workerEnabled = false)
    {
        var world = await AgentWorld.CreateAsync(fixture, configuration: Configuration(workerEnabled));
        var adminAccount = await world.SeedUserAsync(platformAdmin: true);
        var admin = await world.SignInAsync(adminAccount);
        var tenant = await world.CreateTenantAsync();
        var (source, target) = await CreateBoundAreasAsync(admin, world, tenant.Tenant.Id.Value);
        return new Scenario(world, admin, adminAccount, tenant, source, target);
    }

    private async Task<(Area Source, Area Target)> CreateBoundAreasAsync(BrowserSession admin, AgentWorld world, Guid workspaceId)
    {
        var source = await CreateAreaAsync(admin, "source");
        var target = await CreateAreaAsync(admin, "target");
        await BindAsync(world, source.Id, workspaceId);
        return (source, target);
    }

    private async Task AssertRefusedAsBusyAsync(BrowserSession admin, Guid workspaceId, Guid targetAreaId)
    {
        var reply = await RequestMoveAsync(admin, workspaceId, targetAreaId);

        Assert.Equal(HttpStatusCode.Conflict, reply.Status);
        Assert.Equal(WorkspaceMoveCodes.WorkspaceBusy, reply.Error);
        await using var context = fixture.CreatePlatformContext();
        var workspace = new TenantId(workspaceId);
        Assert.False(await context.WorkspaceMoves.AnyAsync(move => move.TenantId == workspace));
        Assert.False(await context.WorkspaceFences.AnyAsync(fence => fence.WorkspaceId == workspace));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveIsRefusedWhileABackupAttemptIsLeasedOrRunning(bool started)
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, Configuration(workerEnabled: false));
        var admin = await scenario.World.SignInAsync(await scenario.World.SeedUserAsync(platformAdmin: true));
        var workspaceId = scenario.Setup.Tenant.Id.Value;
        var (_, target) = await CreateBoundAreasAsync(admin, scenario.World, workspaceId);
        await scenario.StartRunAsync(await scenario.CreateJobAsync());
        var claim = await scenario.ClaimAsync();
        if (started) await scenario.StartAttemptAsync(claim);

        await AssertRefusedAsBusyAsync(admin, workspaceId, target.Id);
    }

    [Fact]
    public async Task MoveIsRefusedWhileARestoreAttemptRuns()
    {
        await using var scenario = await RestoreApiScenario.CreateAsync(fixture, configuration: Configuration(workerEnabled: false));
        var admin = await scenario.World.SignInAsync(await scenario.World.SeedUserAsync(platformAdmin: true));
        var (source, target) = await CreateBoundAreasAsync(admin, scenario.World, scenario.TenantId);
        var backup = await scenario.AcceptBackupAsync();
        await PlaceArtifactAsync(scenario, source, backup);
        await scenario.StartAsync(backup.ArtifactId);
        var restore = await scenario.MustPollRestoreAsync();
        using (var started = await scenario.StartAttemptRawAsync(restore)) Assert.Equal(HttpStatusCode.OK, started.StatusCode);

        await AssertRefusedAsBusyAsync(admin, scenario.TenantId, target.Id);
    }

    [Fact]
    public async Task MoveIsRefusedWhileAnUploadSessionIsOpen()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, Configuration(workerEnabled: false));
        var admin = await scenario.World.SignInAsync(await scenario.World.SeedUserAsync(platformAdmin: true));
        var tenant = scenario.Setup.Tenant.Id;
        var (_, target) = await CreateBoundAreasAsync(admin, scenario.World, tenant.Value);
        await scenario.StartRunAsync(await scenario.CreateJobAsync());
        var claim = await scenario.ClaimAsync();
        await scenario.StartAttemptAsync(claim);
        var now = scenario.Clock.GetUtcNow();
        await AdmissionTestKit.InsertReservationAsync(fixture, tenant, claim.RunId, 100, now, now.AddHours(1));
        await using (var context = fixture.CreatePlatformContext())
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO central_upload_sessions ("Id", "TenantId", "AttemptId", "ReservationId", "State", "TemporaryKey", "FinalKey", "LeaseUntil", "CreatedAt", "UpdatedAt")
                VALUES ({Guid.NewGuid()}, {tenant.Value}, {claim.AttemptId}, {claim.RunId}, 'Open', 'partial', 'final', {now.AddMinutes(5)}, {now}, {now})
                """);
        using (var failed = await scenario.FailRawAsync(claim, "PreCheckFailed"))
            Assert.Equal(HttpStatusCode.NoContent, failed.StatusCode);
        await using (var context = fixture.CreatePlatformContext())
            Assert.Equal(1, await context.Database.SqlQuery<int>(
                $"""SELECT count(*)::int AS "Value" FROM central_upload_sessions WHERE "TenantId" = {tenant.Value} AND "State" = 'Open'""").SingleAsync());

        await AssertRefusedAsBusyAsync(admin, tenant.Value, target.Id);
    }

    private static async Task<string> PlaceArtifactAsync(RestoreApiScenario scenario, Area area, AcceptedBackup backup)
    {
        var path = Path.Combine(area.Root, "tenants", scenario.TenantId.ToString("N"), backup.Key);
        var content = Encoding.UTF8.GetBytes("central artifact");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, content);
        await scenario.ExecuteAsync("""
            WITH artifact AS (UPDATE backup_artifacts SET "ArtifactChecksum" = @checksum, "SizeBytes" = @size WHERE "Id" = @artifact RETURNING 1)
            UPDATE backup_replicas SET "Checksum" = @checksum, "SizeBytes" = @size WHERE "ArtifactId" = @artifact
            """, ("checksum", Convert.ToHexStringLower(SHA256.HashData(content))), ("size", (long)content.Length), ("artifact", backup.ArtifactId));
        return path;
    }

    [Fact]
    public async Task RetentionWaitsWithStorageMovingDuringAMoveAndDeletesAfterIt()
    {
        var configuration = RetentionApiSupport.WorkerConfiguration();
        foreach (var (key, value) in Configuration(workerEnabled: false)) configuration[key] = value;
        await using var scenario = await RestoreApiScenario.CreateAsync(fixture, configuration: configuration);
        var admin = await scenario.World.SignInAsync(await scenario.World.SeedUserAsync(platformAdmin: true));
        var (source, target) = await CreateBoundAreasAsync(admin, scenario.World, scenario.TenantId);
        var backup = await scenario.AcceptBackupAsync();
        var stored = await PlaceArtifactAsync(scenario, source, backup);
        using (var deleted = await scenario.Admin.SendAsync(HttpMethod.Delete, $"{scenario.Root}/backup-artifacts/{backup.ArtifactId}?seenWarning=last_backup", null))
            Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
        var requested = await RequestMoveAsync(admin, scenario.TenantId, target.Id);
        Assert.Equal(HttpStatusCode.Accepted, requested.Status);
        var moveId = requested.Json.GetProperty("moveId").GetGuid();
        using var scope = scenario.World.Factory.Services.CreateScope();
        var retention = scope.ServiceProvider.GetRequiredService<BackupRetentionService>();

        scenario.Clock.Advance(TimeSpan.FromDays(2));
        await retention.RunCycleAsync(CancellationToken.None);

        var waiting = await ReplicaOfAsync(backup.ArtifactId);
        Assert.Equal(BackupDeleteFailureCodes.StorageMoving, waiting.DeleteFailureCode);
        Assert.NotNull(waiting.DeleteNextAttemptAt);
        Assert.Null(waiting.DeletedAt);
        Assert.True(File.Exists(stored));

        var engine = scope.ServiceProvider.GetRequiredService<WorkspaceMoveEngine>();
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < deadline && await engine.ProcessAsync(moveId, CancellationToken.None)) { }
        var moved = Path.Combine(target.Root, "tenants", scenario.TenantId.ToString("N"), backup.Key);
        Assert.True(File.Exists(moved));

        scenario.Clock.Advance(TimeSpan.FromDays(2));
        await retention.RunCycleAsync(CancellationToken.None);

        Assert.Equal(BackupReplicaStatus.Deleted, (await ReplicaOfAsync(backup.ArtifactId)).Status);
        Assert.False(File.Exists(moved));
    }

    private async Task<BackupReplica> ReplicaOfAsync(Guid artifactId)
    {
        await using var context = fixture.CreatePlatformContext();
        return await context.BackupReplicas.AsNoTracking().SingleAsync(replica => replica.ArtifactId == artifactId);
    }

    private static void WriteWorkspace(string path, int files = 3)
    {
        Directory.CreateDirectory(Path.Combine(path, "nested"));
        File.WriteAllBytes(Path.Combine(path, "artifact-one.bpe"), Enumerable.Range(0, 4096).Select(index => (byte)(index % 251)).ToArray());
        File.WriteAllText(Path.Combine(path, "nested", "artifact-two.bpe"), "second artifact");
        File.WriteAllBytes(Path.Combine(path, "empty.bpe"), []);
        for (var index = 0; index < files; index++)
        {
            var directory = Path.Combine(path, "bulk", (index % 20).ToString("D2"));
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory, $"part-{index:D5}.bpe"), Enumerable.Range(0, 1024).Select(offset => (byte)((index + offset) % 251)).ToArray());
        }
    }

    private static Task<ApiReply> RequestMoveAsync(BrowserSession admin, Guid workspaceId, Guid targetAreaId, bool maintenanceConfirmed = true) =>
        CallAsync(admin, HttpMethod.Post, MovesPath, new { workspaceId, targetAreaId, maintenanceConfirmed });

    private static Task<ApiReply> MoveAsync(BrowserSession admin, Guid moveId) =>
        CallAsync(admin, HttpMethod.Get, $"{MovesPath}/{moveId}");

    private static async Task<ApiReply> WaitForAsync(BrowserSession admin, Guid moveId, Func<JsonElement, bool> done, Action<JsonElement>? observe = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(90);
        ApiReply reply;
        do
        {
            reply = await MoveAsync(admin, moveId);
            Assert.Equal(HttpStatusCode.OK, reply.Status);
            var move = reply.Json;
            var total = move.GetProperty("totalBytes").GetInt64();
            Assert.InRange(move.GetProperty("copiedBytes").GetInt64(), 0, total);
            Assert.InRange(move.GetProperty("verifiedBytes").GetInt64(), 0, total);
            Assert.InRange(move.GetProperty("reservedBytes").GetInt64(), 0, total);
            observe?.Invoke(move);
            if (done(move)) return reply;
            await Task.Delay(10);
        }
        while (DateTime.UtcNow < deadline);
        throw new TimeoutException($"The move did not reach the expected state; last reply was {reply.Json.GetRawText()}.");
    }

    private static string StateOf(JsonElement move) => move.GetProperty("state").GetString()!;

    private async Task CleanUpAsync(Guid workspaceId)
    {
        var workspace = new TenantId(workspaceId);
        await using var context = fixture.CreatePlatformContext();
        await context.WorkspaceMoves.Where(move => move.TenantId == workspace).ExecuteDeleteAsync();
        await context.WorkspaceFences.Where(fence => fence.WorkspaceId == workspace).ExecuteDeleteAsync();
    }

    private static async Task<List<BackupPlatform.Domain.Audit.AuditEvent>> AuditsAsync(PostgreSqlFixture fixture, Guid workspaceId) =>
        await AuditOfTenantAsync(fixture, new TenantId(workspaceId));

    [Fact]
    public async Task RequestWithoutMaintenanceConfirmationIsRefusedAndAudited()
    {
        await using var scenario = await CreateAsync();
        WriteWorkspace(scenario.SourcePath);

        var reply = await RequestMoveAsync(scenario.Admin, scenario.WorkspaceId, scenario.Target.Id, maintenanceConfirmed: false);

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal(WorkspaceMoveCodes.MaintenanceNotConfirmed, reply.Error);
        var audit = Assert.Single(await AuditsAsync(fixture, scenario.WorkspaceId), item => item.Action == "storage_move.requested");
        Assert.Equal("storage_move.requested", audit.Action);
        Assert.Equal((scenario.AdminAccount.UserId, BackupPlatform.Domain.Audit.AuditActorKind.PlatformAdmin), (audit.ActorUserId, audit.ActorKind));
        Assert.Equal(("workspace", scenario.WorkspaceId.ToString()), (audit.TargetType, audit.TargetId));
        using var details = JsonDocument.Parse(audit.DetailsJson);
        Assert.Equal("refused", details.RootElement.GetProperty("outcome").GetString());
        Assert.Equal(WorkspaceMoveCodes.MaintenanceNotConfirmed, details.RootElement.GetProperty("code").GetString());
        Assert.Equal(scenario.Target.Id.ToString("D"), details.RootElement.GetProperty("targetAreaId").GetString());
        Assert.DoesNotContain(scenario.Source.Root, audit.DetailsJson, StringComparison.Ordinal);
        Assert.DoesNotContain("artifact", audit.DetailsJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MoveCompletesWithTheBindingSwitchedAndProgressWithinTheTotal()
    {
        await using var scenario = await CreateAsync();
        WriteWorkspace(scenario.SourcePath, files: 3000);
        var sourceBytes = Directory.EnumerateFiles(scenario.SourcePath, "*", SearchOption.AllDirectories)
            .ToDictionary(file => Path.GetRelativePath(scenario.SourcePath, file), File.ReadAllBytes);

        var requested = await RequestMoveAsync(scenario.Admin, scenario.WorkspaceId, scenario.Target.Id);
        Assert.Equal(HttpStatusCode.Accepted, requested.Status);
        var moveId = requested.Json.GetProperty("moveId").GetGuid();
        using var scope = scenario.World.Factory.Services.CreateScope();
        var engine = scope.ServiceProvider.GetRequiredService<WorkspaceMoveEngine>();
        async Task StepAsync(string expectedState)
        {
            Assert.True(await engine.ProcessAsync(moveId, CancellationToken.None));
            var move = (await MoveAsync(scenario.Admin, moveId)).Json;
            Assert.Equal(expectedState, StateOf(move));
            var total = move.GetProperty("totalBytes").GetInt64();
            Assert.InRange(move.GetProperty("copiedBytes").GetInt64(), 0, total);
            Assert.InRange(move.GetProperty("verifiedBytes").GetInt64(), 0, total);
            Assert.InRange(move.GetProperty("reservedBytes").GetInt64(), 0, total);
        }

        await StepAsync("copying");
        await StepAsync("verifying");
        Assert.True(Directory.Exists(Path.Combine(scenario.Target.Root, ".workspace-moves", moveId.ToString("N"))));
        await StepAsync("committing");
        Assert.True(Directory.Exists(scenario.TargetPath));
        for (var step = 0; step < 5 && await engine.ProcessAsync(moveId, CancellationToken.None); step++) { }
        var completed = await MoveAsync(scenario.Admin, moveId);
        Assert.Equal("completed", StateOf(completed.Json));
        Assert.Equal("done", completed.Json.GetProperty("cleanupState").GetString());
        Assert.Equal(sourceBytes.Values.Sum(content => (long)content.Length), completed.Json.GetProperty("totalBytes").GetInt64());
        Assert.Equal(completed.Json.GetProperty("totalBytes").GetInt64(), completed.Json.GetProperty("verifiedBytes").GetInt64());

        Assert.False(Directory.Exists(scenario.SourcePath));
        Assert.True(Directory.Exists(scenario.TargetPath));
        foreach (var (relative, content) in sourceBytes)
            Assert.Equal(content, File.ReadAllBytes(Path.Combine(scenario.TargetPath, relative)));

        var workspaces = await CallAsync(scenario.Admin, HttpMethod.Get, $"{AreasPath}/{scenario.Target.Id}/workspaces");
        Assert.Contains(workspaces.Json.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("id").GetGuid() == scenario.WorkspaceId);

        var audits = await AuditsAsync(fixture, scenario.WorkspaceId);
        Assert.Contains(audits, audit => audit.Action == "storage_move.requested" && audit.ActorKind == BackupPlatform.Domain.Audit.AuditActorKind.PlatformAdmin);
        Assert.Contains(audits, audit => audit.Action == "storage_move.started" && audit.ActorKind == BackupPlatform.Domain.Audit.AuditActorKind.System);
        Assert.Contains(audits, audit => audit.Action == "storage_move.committed" && audit.ActorKind == BackupPlatform.Domain.Audit.AuditActorKind.System);
        Assert.Contains(audits, audit => audit.Action == "storage_move.completed" && audit.ActorKind == BackupPlatform.Domain.Audit.AuditActorKind.System);
        Assert.All(audits, audit => Assert.DoesNotContain(scenario.Source.Root, audit.DetailsJson, StringComparison.Ordinal));
    }

    [Fact]
    public async Task PendingMoveProtectsBothAreasAndGatesPublicPaths()
    {
        await using var scenario = await CreateAsync();
        WriteWorkspace(scenario.SourcePath);
        var agent = await scenario.World.EnrollAsync(scenario.Tenant);

        var requested = await RequestMoveAsync(scenario.Admin, scenario.WorkspaceId, scenario.Target.Id);
        Assert.Equal(HttpStatusCode.Accepted, requested.Status);
        var moveId = requested.Json.GetProperty("moveId").GetGuid();
        Assert.Equal("pending", (await MoveAsync(scenario.Admin, moveId)).Json.GetProperty("state").GetString());

        var second = await RequestMoveAsync(scenario.Admin, scenario.WorkspaceId, scenario.Target.Id);
        Assert.Equal(HttpStatusCode.Conflict, second.Status);
        Assert.Equal(WorkspaceMoveCodes.MoveInProgress, second.Error);

        foreach (var area in new[] { scenario.Source, scenario.Target })
        {
            var deleted = await CallAsync(scenario.Admin, HttpMethod.Delete, $"{AreasPath}/{area.Id}");
            Assert.Equal(HttpStatusCode.Conflict, deleted.Status);
            Assert.Equal("area_has_pending_move", deleted.Error);
            var elsewhere = Path.Combine(_root, "elsewhere-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(elsewhere);
            var retargeted = await CallAsync(scenario.Admin, HttpMethod.Put, $"{AreasPath}/{area.Id}",
                new { rootDirectory = elsewhere });
            Assert.Equal(HttpStatusCode.Conflict, retargeted.Status);
            Assert.Equal("area_has_pending_move", retargeted.Error);
        }

        using var polled = await scenario.World.PollAsync(agent);
        Assert.Equal(HttpStatusCode.Conflict, polled.StatusCode);
        var refusal = AgentWorld.ReadJson(polled);
        Assert.Equal(WorkspaceFenceRefusal.StorageMoving, refusal.GetProperty("error").GetString());
        Assert.Equal(WorkspaceFenceRefusal.StorageMovingMessage, refusal.GetProperty("message").GetString());

        await CleanUpAsync(scenario.WorkspaceId);
    }

    [Fact]
    public async Task MoveToADisabledAreaIsRefusedAndAudited()
    {
        await using var scenario = await CreateAsync();
        WriteWorkspace(scenario.SourcePath);
        var disabled = await CallAsync(scenario.Admin, HttpMethod.Put, $"{AreasPath}/{scenario.Target.Id}", new { enabled = false });
        Assert.Equal(HttpStatusCode.OK, disabled.Status);

        var reply = await RequestMoveAsync(scenario.Admin, scenario.WorkspaceId, scenario.Target.Id);

        Assert.Equal(HttpStatusCode.Conflict, reply.Status);
        Assert.Equal(WorkspaceMoveCodes.AreaDisabled, reply.Error);
        var audit = Assert.Single(await AuditsAsync(fixture, scenario.WorkspaceId), item => item.Action == "storage_move.requested");
        using var details = JsonDocument.Parse(audit.DetailsJson);
        Assert.Equal(("refused", WorkspaceMoveCodes.AreaDisabled),
            (details.RootElement.GetProperty("outcome").GetString(), details.RootElement.GetProperty("code").GetString()));
    }

    [Fact]
    public async Task FailedCleanupIsRetriedThroughTheEndpointAndIsIdempotentAfterSuccess()
    {
        await using var scenario = await CreateAsync(workerEnabled: true);
        WriteWorkspace(scenario.SourcePath);
        var locked = Path.Combine(scenario.SourcePath, "locked");
        Directory.CreateDirectory(locked);
        await File.WriteAllTextAsync(Path.Combine(locked, "held.bpe"), "held");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        var requested = await RequestMoveAsync(scenario.Admin, scenario.WorkspaceId, scenario.Target.Id);
        Assert.Equal(HttpStatusCode.Accepted, requested.Status);
        var moveId = requested.Json.GetProperty("moveId").GetGuid();

        var failed = await WaitForAsync(scenario.Admin, moveId,
            move => StateOf(move) == "cleaning" && move.GetProperty("cleanupState").GetString() == "failed");
        Assert.Equal(WorkspaceMoveCodes.CleanupFailed, failed.Json.GetProperty("lastError").GetString());
        Assert.True(Directory.Exists(scenario.SourcePath));

        var blocked = await RequestMoveAsync(scenario.Admin, scenario.WorkspaceId, scenario.Target.Id);
        Assert.Equal(HttpStatusCode.Conflict, blocked.Status);

        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var retried = await CallAsync(scenario.Admin, HttpMethod.Post, $"{MovesPath}/{moveId}/retry-cleanup");
        Assert.Equal(HttpStatusCode.Accepted, retried.Status);
        Assert.Equal("retried", retried.Json.GetProperty("outcome").GetString());

        await WaitForAsync(scenario.Admin, moveId, move => StateOf(move) == "completed");

        var again = await CallAsync(scenario.Admin, HttpMethod.Post, $"{MovesPath}/{moveId}/retry-cleanup");
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Equal("already_cleaned", again.Json.GetProperty("outcome").GetString());
        Assert.Equal("completed", (await MoveAsync(scenario.Admin, moveId)).Json.GetProperty("state").GetString());
        Assert.False(Directory.Exists(scenario.SourcePath));

        var audits = await AuditsAsync(fixture, scenario.WorkspaceId);
        Assert.True(audits.Any(audit => audit.Action == "storage_move.cleanup_failed" && audit.ActorKind == BackupPlatform.Domain.Audit.AuditActorKind.System),
            string.Join(",", audits.Select(audit => audit.Action)));
        Assert.Contains(audits, audit => audit.Action == "storage_move.cleanup_retried"
            && audit.ActorUserId == scenario.AdminAccount.UserId && audit.ActorKind == BackupPlatform.Domain.Audit.AuditActorKind.PlatformAdmin);
    }

    [Fact]
    public async Task AnotherWorkspaceMoveIsUnaffectedByAFailedCleanup()
    {
        await using var scenario = await CreateAsync(workerEnabled: true);
        WriteWorkspace(scenario.SourcePath);
        var locked = Path.Combine(scenario.SourcePath, "locked");
        Directory.CreateDirectory(locked);
        await File.WriteAllTextAsync(Path.Combine(locked, "held.bpe"), "held");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        var first = await RequestMoveAsync(scenario.Admin, scenario.WorkspaceId, scenario.Target.Id);
        var firstId = first.Json.GetProperty("moveId").GetGuid();
        await WaitForAsync(scenario.Admin, firstId,
            move => StateOf(move) == "cleaning" && move.GetProperty("cleanupState").GetString() == "failed");

        var other = await scenario.World.CreateTenantAsync();
        await BindAsync(scenario.World, scenario.Source.Id, other.Tenant.Id.Value);
        var otherPath = Path.Combine(scenario.Source.Root, "tenants", other.Tenant.Id.Value.ToString("N"));
        WriteWorkspace(otherPath);
        var second = await RequestMoveAsync(scenario.Admin, other.Tenant.Id.Value, scenario.Target.Id);
        Assert.Equal(HttpStatusCode.Accepted, second.Status);
        await WaitForAsync(scenario.Admin, second.Json.GetProperty("moveId").GetGuid(), move => StateOf(move) == "completed");

        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        ApiReply retried;
        var retryDeadline = DateTime.UtcNow.AddSeconds(90);
        do
        {
            retried = await CallAsync(scenario.Admin, HttpMethod.Post, $"{MovesPath}/{firstId}/retry-cleanup");
            if (retried.Status != HttpStatusCode.Conflict) break;
            await Task.Delay(100);
        }
        while (DateTime.UtcNow < retryDeadline);
        Assert.Contains(retried.Status, new[] { HttpStatusCode.Accepted, HttpStatusCode.OK });
        await WaitForAsync(scenario.Admin, firstId, move => StateOf(move) == "completed");
    }

    [Fact]
    public async Task RestartResumesTheMoveAndRestoresTheFenceBeforeServingWork()
    {
        Guid moveId;
        Guid workspaceId;
        Area target;
        string targetPath;
        EnrolledAgent agent;
        Dictionary<string, byte[]> sourceBytes;
        await using (var scenario = await CreateAsync())
        {
            WriteWorkspace(scenario.SourcePath);
            sourceBytes = Directory.EnumerateFiles(scenario.SourcePath, "*", SearchOption.AllDirectories)
                .ToDictionary(file => Path.GetRelativePath(scenario.SourcePath, file), File.ReadAllBytes);
            agent = await scenario.World.EnrollAsync(scenario.Tenant);
            var requested = await RequestMoveAsync(scenario.Admin, scenario.WorkspaceId, scenario.Target.Id);
            Assert.Equal(HttpStatusCode.Accepted, requested.Status);
            moveId = requested.Json.GetProperty("moveId").GetGuid();
            workspaceId = scenario.WorkspaceId;
            target = scenario.Target;
            targetPath = scenario.TargetPath;
        }

        await using var restarted = await AgentWorld.CreateAsync(fixture, configuration: Configuration(workerEnabled: true));
        var admin = await restarted.SignInAsync(await restarted.SeedUserAsync(platformAdmin: true));
        using (var refused = await restarted.PollAsync(agent))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal(WorkspaceFenceRefusal.StorageMoving, AgentWorld.ReadJson(refused).GetProperty("error").GetString());
        }
        await WaitForAsync(admin, moveId, move => StateOf(move) == "completed");
        Assert.True(Directory.Exists(targetPath));
        foreach (var (relative, content) in sourceBytes)
            Assert.Equal(content, File.ReadAllBytes(Path.Combine(targetPath, relative)));
        var workspaces = await CallAsync(admin, HttpMethod.Get, $"{AreasPath}/{target.Id}/workspaces");
        Assert.Contains(workspaces.Json.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == workspaceId);
    }
}
