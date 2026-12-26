using System.Net;
using System.Text.Json;
using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Health;
using BackupPlatform.Api.Storage;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.IntegrationTests.ManagedService;
using BackupPlatform.StorageProviders.Central;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using static BackupPlatform.IntegrationTests.ManagedService.ManagedServiceTestSupport;

namespace BackupPlatform.IntegrationTests;

public sealed class PlatformStorageAreaIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>, IDisposable
{
    private const string AreasPath = "/api/platform/storage/areas";
    private readonly string _root = CreateRoot();
    private static string CreateRoot()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "bp-tests", "bp-areas-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllLines(Path.Combine(root, "test-mountinfo"),
        [
            "21 1 0:21 / / rw,relatime - overlay overlay rw",
            $"33 21 8:16 / {root} rw,relatime - ext4 /dev/sdb1 rw"
        ]);
        return root;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string NewDirectory(string name)
    {
        var path = Path.Combine(_root, name);
        System.IO.Directory.CreateDirectory(path);
        return path;
    }

    private static string UniqueName(string prefix = "Area") => $"{prefix} {Guid.NewGuid():N}";

    private async Task<(AgentWorld World, BrowserSession Admin, Account Account)> StartAsync(PostgreSqlFixture fixture)
    {
        var mountInfoFile = Path.Combine(_root, "test-mountinfo");
        await File.WriteAllLinesAsync(mountInfoFile,
        [
            "21 1 0:21 / / rw,relatime - overlay overlay rw",
            $"33 21 8:16 / {_root} rw,relatime - ext4 /dev/sdb1 rw"
        ]);
        var world = await AgentWorld.CreateAsync(fixture, configuration: new Dictionary<string, string?>
        {
            ["Storage:Areas:CatalogRefreshSeconds"] = "1",
            ["Storage:Areas:MountInfoPath"] = mountInfoFile
        });
        var account = await world.SeedUserAsync(platformAdmin: true);
        return (world, await world.SignInAsync(account), account);
    }

    private static Task<ApiReply> CreateAsync(BrowserSession admin, object body) =>
        CallAsync(admin, HttpMethod.Post, AreasPath, body);

    private static async Task<JsonElement[]> ListAsync(BrowserSession admin)
    {
        var reply = await CallAsync(admin, HttpMethod.Get, AreasPath);
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        return reply.Json.GetProperty("items").EnumerateArray().ToArray();
    }

    private static JsonElement Single(JsonElement[] items, Guid id) =>
        items.Single(item => item.GetProperty("id").GetGuid() == id);

    private static string? ActualMountSource(string path)
    {
        string? source = null;
        var matched = 0;
        foreach (var line in File.ReadLines("/proc/self/mountinfo"))
        {
            var fields = line.Split(' ');
            var separator = Array.IndexOf(fields, "-", 5);
            if (separator < 0) continue;
            var point = fields[4];
            if (!(path == point || path.StartsWith(point == "/" ? "/" : point + "/", StringComparison.Ordinal))) continue;
            if (point.Length <= matched) continue;
            matched = point.Length;
            source = fields[separator + 2];
        }
        return source;
    }

    [Fact]
    public async Task Create_persists_the_area_and_returns_live_capacity()
    {
        var (world, admin, _) = await StartAsync(fixture);
        await using var _ = world;
        var root = NewDirectory("create");
        var name = UniqueName();

        var reply = await CreateAsync(admin, new { name, rootDirectory = root });

        Assert.Equal(HttpStatusCode.Created, reply.Status);
        var area = reply.Json;
        Assert.NotEqual(Guid.Empty, area.GetProperty("id").GetGuid());
        Assert.Equal(name, area.GetProperty("name").GetString());
        Assert.Equal(Path.GetFullPath(root), area.GetProperty("rootDirectory").GetString());
        Assert.False(string.IsNullOrWhiteSpace(area.GetProperty("volumeIdentity").GetString()));
        Assert.True(area.GetProperty("enabled").GetBoolean());
        Assert.False(area.GetProperty("mountCheckRequired").GetBoolean());
        Assert.Equal(JsonValueKind.Null, area.GetProperty("mountSource").ValueKind);
        Assert.Equal(area.GetProperty("createdAt").GetDateTimeOffset(), area.GetProperty("updatedAt").GetDateTimeOffset());

        var capacity = area.GetProperty("capacity");
        Assert.True(capacity.GetProperty("available").GetBoolean());
        var total = capacity.GetProperty("totalBytes").GetInt64();
        var free = capacity.GetProperty("freeBytes").GetInt64();
        Assert.True(total > 0);
        Assert.True(free > 0);
        Assert.Equal(total, capacity.GetProperty("usedBytes").GetInt64() + free);
        var reserved = area.GetProperty("reservedFreeBytes").GetInt64();
        Assert.Equal(Math.Max(1, (long)Math.Ceiling(total * 0.05)), reserved);
        Assert.InRange(capacity.GetProperty("allocatableBytes").GetInt64(), 0, free - reserved);

        Assert.True(area.GetProperty("lastCheckedAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(-2));
        var listed = Single(await ListAsync(admin), area.GetProperty("id").GetGuid());
        Assert.Equal(name, listed.GetProperty("name").GetString());
        Assert.Equal(root, listed.GetProperty("rootDirectory").GetString());
        Assert.True(listed.GetProperty("lastCheckedAt").GetDateTimeOffset() >= area.GetProperty("lastCheckedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task An_explicit_reserve_is_stored_and_returned()
    {
        var (world, admin, _) = await StartAsync(fixture);
        await using var _ = world;

        var reply = await CreateAsync(admin, new { name = UniqueName(), rootDirectory = NewDirectory("reserve"), reservedFreeBytes = 12345L });

        Assert.Equal(HttpStatusCode.Created, reply.Status);
        Assert.Equal(12345, reply.Json.GetProperty("reservedFreeBytes").GetInt64());
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("relative")]
    [InlineData("file")]
    [InlineData("unreadable")]
    [InlineData("readonly")]
    public async Task Create_refuses_a_bad_path_with_its_contract_code(string kind)
    {
        var (world, admin, _) = await StartAsync(fixture);
        await using var _ = world;
        string path;
        if (kind == "missing") path = Path.Combine(_root, "does-not-exist");
        else if (kind == "relative") path = "relative/path";
        else if (kind == "file")
        {
            path = Path.Combine(_root, "a-file");
            File.WriteAllText(path, "x");
        }
        else path = NewDirectory(kind);
        var expected = kind switch
        {
            "file" => "path_not_directory",
            "readonly" => "path_not_writable",
            _ => "invalid_path"
        };
        if (kind is "unreadable" or "readonly")
            SetMode(path, kind == "unreadable" ? UnixFileMode.None : UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var reply = await CreateAsync(admin, new { name = UniqueName(), rootDirectory = path });
            Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
            Assert.Equal(expected, reply.Json.GetProperty("error").GetString());
        }
        finally
        {
            if (kind is "unreadable" or "readonly") SetMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static void SetMode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, mode);
    }

    [Fact]
    public async Task Create_refuses_duplicate_nested_and_aliased_roots()
    {
        var (world, admin, _) = await StartAsync(fixture);
        await using var _ = world;
        var basePath = NewDirectory("duplicates");
        var first = Path.Combine(basePath, "first");
        System.IO.Directory.CreateDirectory(first);
        var name = UniqueName();
        Assert.Equal(HttpStatusCode.Created, (await CreateAsync(admin, new { name, rootDirectory = first })).Status);

        var sameRoot = await CreateAsync(admin, new { name = UniqueName(), rootDirectory = first });
        Assert.Equal(HttpStatusCode.Conflict, sameRoot.Status);
        Assert.Equal("root_taken", sameRoot.Json.GetProperty("error").GetString());

        var alias = Path.Combine(basePath, "alias");
        System.IO.Directory.CreateSymbolicLink(alias, first);
        var aliased = await CreateAsync(admin, new { name = UniqueName(), rootDirectory = alias });
        Assert.Equal(HttpStatusCode.Conflict, aliased.Status);
        Assert.Equal("root_taken", aliased.Json.GetProperty("error").GetString());

        var child = Path.Combine(first, "child");
        System.IO.Directory.CreateDirectory(child);
        var nested = await CreateAsync(admin, new { name = UniqueName(), rootDirectory = child });
        Assert.Equal(HttpStatusCode.BadRequest, nested.Status);
        Assert.Equal("path_overlaps", nested.Json.GetProperty("error").GetString());

        var parent = await CreateAsync(admin, new { name = UniqueName(), rootDirectory = basePath });
        Assert.Equal(HttpStatusCode.BadRequest, parent.Status);
        Assert.Equal("path_overlaps", parent.Json.GetProperty("error").GetString());

        var other = NewDirectory("duplicates-other");
        var sameName = await CreateAsync(admin, new { name, rootDirectory = other });
        Assert.Equal(HttpStatusCode.Conflict, sameName.Status);
        Assert.Equal("name_taken", sameName.Json.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Mount_check_needs_a_source_and_matches_the_observed_mount()
    {
        var (world, admin, _) = await StartAsync(fixture);
        await using var _ = world;
        var root = NewDirectory("mount");

        var missing = await CreateAsync(admin, new { name = UniqueName(), rootDirectory = root, mountCheck = new { required = true } });
        Assert.Equal(HttpStatusCode.BadRequest, missing.Status);
        Assert.Equal("invalid_request", missing.Json.GetProperty("error").GetString());

        var wrong = await CreateAsync(admin, new { name = UniqueName(), rootDirectory = root, mountCheck = new { required = true, source = "definitely-not-a-mount-source" } });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.Status);
        Assert.Equal("mount_mismatch", wrong.Json.GetProperty("error").GetString());

        var containingSource = "/dev/sdb1";
        var notMount = await CreateAsync(admin, new { name = UniqueName(), rootDirectory = root, mountCheck = new { required = true, source = containingSource } });
        Assert.Equal(HttpStatusCode.BadRequest, notMount.Status);
        Assert.Equal("mount_mismatch", notMount.Json.GetProperty("error").GetString());

        var live = await CreateAsync(admin, new { name = UniqueName("Live"), rootDirectory = root });
        Assert.Equal(HttpStatusCode.Created, live.Status);
        var capacity = live.Json.GetProperty("capacity");
        Assert.True(capacity.GetProperty("available").GetBoolean());
        Assert.Equal(JsonValueKind.Null, capacity.GetProperty("unavailableReason").ValueKind);
        var deleted = await CallAsync(admin, HttpMethod.Delete, $"{AreasPath}/{live.Json.GetProperty("id").GetGuid()}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.Status);
        var mountPoint = _root;
        var source = containingSource;
        var accepted = await CreateAsync(admin, new { name = UniqueName(), rootDirectory = mountPoint, mountCheck = new { required = true, source } });
        Assert.Equal(HttpStatusCode.Created, accepted.Status);
        Assert.True(accepted.Json.GetProperty("mountCheckRequired").GetBoolean());
        Assert.Equal(source, accepted.Json.GetProperty("mountSource").GetString());
    }

    [Fact]
    public async Task An_area_reports_unavailable_reasons_from_a_live_probe()
    {
        var (world, admin, _) = await StartAsync(fixture);
        await using var _ = world;
        var root = NewDirectory("states");
        var created = await CreateAsync(admin, new { name = UniqueName(), rootDirectory = root });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var id = created.Json.GetProperty("id").GetGuid();

        static JsonElement CapacityOf(JsonElement[] items, Guid id) => Single(items, id).GetProperty("capacity");
        static bool IsAvailable(JsonElement capacity) => capacity.GetProperty("available").GetBoolean();

        try
        {
            Assert.True(IsAvailable(CapacityOf(await ListAsync(admin), id)));

            SetMode(root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var notWritable = CapacityOf(await ListAsync(admin), id);
            Assert.False(IsAvailable(notWritable));
            Assert.Equal("not_writable", notWritable.GetProperty("unavailableReason").GetString());

            SetMode(root, UnixFileMode.None);
            var unreadable = CapacityOf(await ListAsync(admin), id);
            Assert.False(IsAvailable(unreadable));
            Assert.Equal("unreadable", unreadable.GetProperty("unavailableReason").GetString());
        }
        finally
        {
            SetMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Assert.True(IsAvailable(CapacityOf(await ListAsync(admin), id)));

        Directory.Delete(root, recursive: true);
        var missingList = Single(await ListAsync(admin), id);
        var missing = missingList.GetProperty("capacity");
        Assert.False(IsAvailable(missing));
        Assert.Equal("root_missing", missing.GetProperty("unavailableReason").GetString());
        Assert.True(missingList.GetProperty("lastCheckedAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(-2));
    }

    [Fact]
    public async Task Only_a_platform_admin_reaches_the_area_endpoints()
    {
        var (world, admin, _) = await StartAsync(fixture);
        await using var _ = world;
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(admin, HttpMethod.Get, AreasPath)).Status);

        var tenant = await world.CreateTenantAsync();
        var tenantReply = await CallAsync(tenant.Admin, HttpMethod.Get, AreasPath);
        Assert.Equal(HttpStatusCode.Forbidden, tenantReply.Status);
        var tenantCreate = await CallAsync(tenant.Admin, HttpMethod.Post, AreasPath, new { name = UniqueName(), rootDirectory = NewDirectory("tenant") });
        Assert.Equal(HttpStatusCode.Forbidden, tenantCreate.Status);

        using var anonymous = await world.Anonymous.GetAsync(AreasPath);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task Areas_survive_a_restart_without_seeding_and_a_deleted_area_does_not_reappear()
    {
        Guid id;
        string name;
        var first = await StartAsync(fixture);
        await using (first.World)
        {
            name = UniqueName();
            var created = await CreateAsync(first.Admin, new { name, rootDirectory = NewDirectory("restart") });
            Assert.Equal(HttpStatusCode.Created, created.Status);
            id = created.Json.GetProperty("id").GetGuid();
        }

        var second = await StartAsync(fixture);
        await using (second.World)
        {
            var listed = Single(await ListAsync(second.Admin), id);
            Assert.Equal(name, listed.GetProperty("name").GetString());
        }

        await using (var context = fixture.CreatePlatformContext())
            Assert.Equal(1, await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM storage_areas WHERE \"Id\" = {id}"));

        var third = await StartAsync(fixture);
        await using (third.World)
        {
            var listed = await ListAsync(third.Admin);
            Assert.DoesNotContain(listed, item => item.GetProperty("id").GetGuid() == id);
        }
    }

    [Fact]
    public async Task Create_is_audited_with_the_admin_and_the_area_identifier()
    {
        var (world, admin, account) = await StartAsync(fixture);
        await using var _ = world;
        var created = await CreateAsync(admin, new { name = UniqueName(), rootDirectory = NewDirectory("audit") });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var id = created.Json.GetProperty("id").GetGuid();

        await using var context = fixture.CreatePlatformContext();
        var audit = await context.AuditEvents.SingleAsync(item => item.Action == "storage_area.created" && item.TargetId == id.ToString("D"));
        Assert.Equal(account.UserId, audit.ActorUserId);
        Assert.Equal(BackupPlatform.Domain.Audit.AuditActorKind.PlatformAdmin, audit.ActorKind);
        Assert.Equal("storage_area", audit.TargetType);
        Assert.Contains(created.Json.GetProperty("rootDirectory").GetString()!, audit.DetailsJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_created_area_is_visible_at_once_and_a_direct_database_change_appears_within_the_interval()
    {
        var (world, admin, _) = await StartAsync(fixture);
        await using var _ = world;
        var created = await CreateAsync(admin, new { name = UniqueName(), rootDirectory = NewDirectory("refresh") });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var id = created.Json.GetProperty("id").GetGuid();
        Assert.Contains(await ListAsync(admin), item => item.GetProperty("id").GetGuid() == id);

        var renamed = UniqueName("Renamed");
        await using (var context = fixture.CreatePlatformContext())
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE storage_areas SET \"Name\" = {renamed}, \"NormalizedName\" = lower({renamed}) WHERE \"Id\" = {id}");
        }

        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if ((await ListAsync(admin)).Single(item => item.GetProperty("id").GetGuid() == id).GetProperty("name").GetString() == renamed) return;
            await Task.Delay(200);
        }
        Assert.Fail("The direct database change did not appear through the public read within the refresh interval.");
    }

    [Fact]
    public async Task The_catalog_refresh_interval_defaults_to_sixty_seconds()
    {
        var world = await AgentWorld.CreateAsync(fixture);
        await using var _ = world;
        var options = world.Factory.Services.GetRequiredService<StorageAreaCatalogOptions>();
        Assert.Equal(60, options.CatalogRefreshSeconds);
    }

    [Fact]
    public async Task Concurrent_creates_of_nested_roots_cannot_both_succeed()
    {
        var (world, admin, account) = await StartAsync(fixture);
        await using var _ = world;
        var other = await world.SignInAsync(account);
        var parent = NewDirectory("race");
        var child = Path.Combine(parent, "child");
        System.IO.Directory.CreateDirectory(child);

        var replies = await Task.WhenAll(
            CreateAsync(admin, new { name = UniqueName(), rootDirectory = parent }),
            CreateAsync(other, new { name = UniqueName(), rootDirectory = child }));

        Assert.Single(replies, reply => reply.Status == HttpStatusCode.Created);
        var refused = Assert.Single(replies, reply => reply.Status != HttpStatusCode.Created);
        Assert.Equal("path_overlaps", refused.Json.GetProperty("error").GetString());
    }

    private static StorageAreaAssignmentService AssignmentOf(AgentWorld world, out IServiceScope scope)
    {
        scope = world.Factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<StorageAreaAssignmentService>();
    }

    private static Task<ApiReply> GetAsync(BrowserSession admin, Guid id) =>
        CallAsync(admin, HttpMethod.Get, $"{AreasPath}/{id}");

    private static Task<ApiReply> EditAsync(BrowserSession admin, Guid id, object body) =>
        CallAsync(admin, HttpMethod.Put, $"{AreasPath}/{id}", body);

    private static Task<ApiReply> DeleteAsync(BrowserSession admin, Guid id) =>
        CallAsync(admin, HttpMethod.Delete, $"{AreasPath}/{id}");

    private async Task<Guid> CreateAreaAsync(BrowserSession admin, string name, string? root = null)
    {
        var reply = await CreateAsync(admin, new { name, rootDirectory = root ?? NewDirectory(Guid.NewGuid().ToString("N")) });
        Assert.Equal(HttpStatusCode.Created, reply.Status);
        return reply.Json.GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Get_returns_one_area_and_an_unknown_area_is_not_found()
    {
        var (world, admin, _) = await StartAsync(fixture);
        await using var _ = world;
        var created = await CreateAsync(admin, new { name = UniqueName(), rootDirectory = NewDirectory("get") });
        var id = created.Json.GetProperty("id").GetGuid();

        var reply = await GetAsync(admin, id);

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal(id, reply.Json.GetProperty("id").GetGuid());
        Assert.Equal(created.Json.GetProperty("createdAt").GetDateTimeOffset(), reply.Json.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal(created.Json.GetProperty("updatedAt").GetDateTimeOffset(), reply.Json.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Equal(0, reply.Json.GetProperty("workspaceCount").GetInt32());
        Assert.False(reply.Json.GetProperty("serving").GetBoolean());

        var missing = await GetAsync(admin, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, missing.Status);
        Assert.Equal("area_not_found", missing.Json.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Rename_and_reserve_return_the_updated_area_and_move_no_data()
    {
        var (world, admin, _) = await StartAsync(fixture);
        await using var _ = world;
        var root = NewDirectory("edit-data");
        var id = await CreateAreaAsync(admin, UniqueName(), root);
        var file = Path.Combine(root, "payload.txt");
        await File.WriteAllTextAsync(file, "payload");

        var name = UniqueName("Renamed");
        var reply = await EditAsync(admin, id, new { name, reservedFreeBytes = 4242L });

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal(name, reply.Json.GetProperty("name").GetString());
        Assert.Equal(4242, reply.Json.GetProperty("reservedFreeBytes").GetInt64());
        Assert.Equal(Path.GetFullPath(root), reply.Json.GetProperty("rootDirectory").GetString());
        Assert.True(reply.Json.GetProperty("updatedAt").GetDateTimeOffset() >= reply.Json.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal("payload", await File.ReadAllTextAsync(file));
        Assert.Equal(name, Single(await ListAsync(admin), id).GetProperty("name").GetString());
    }

    [Fact]
    public async Task Clearing_the_reserve_sets_automatic_and_renaming_an_unreadable_area_succeeds()
    {
        var (world, admin, _) = await StartAsync(fixture);
        await using var _ = world;
        var root = NewDirectory("clear-reserve");
        var id = await CreateAreaAsync(admin, UniqueName(), root);

        var reserved = await EditAsync(admin, id, new { reservedFreeBytes = 4242L });
        Assert.Equal(HttpStatusCode.OK, reserved.Status);
        Assert.Equal(4242, reserved.Json.GetProperty("reservedFreeBytes").GetInt64());

        var cleared = await EditAsync(admin, id, new { clearReservedFreeBytes = true });
        Assert.Equal(HttpStatusCode.OK, cleared.Status);
        var total = cleared.Json.GetProperty("capacity").GetProperty("totalBytes").GetInt64();
        Assert.Equal(Math.Max(1, (long)Math.Ceiling(total * 0.05)), cleared.Json.GetProperty("reservedFreeBytes").GetInt64());
        await using (var context = fixture.CreatePlatformContext())
            Assert.Null((await context.StorageAreas.SingleAsync(item => item.Id == id)).ReservedFreeBytes);

        var contradictory = await EditAsync(admin, id, new { clearReservedFreeBytes = true, reservedFreeBytes = 100L });
        Assert.Equal(HttpStatusCode.BadRequest, contradictory.Status);
        Assert.Equal("invalid_value", contradictory.Json.GetProperty("code").GetString());

        SetMode(root, UnixFileMode.None);
        try
        {
            var name = UniqueName("Unreadable");
            var renamed = await EditAsync(admin, id, new { name });
            Assert.Equal(HttpStatusCode.OK, renamed.Status);
            Assert.Equal(name, renamed.Json.GetProperty("name").GetString());
            Assert.Equal(Path.GetFullPath(root), renamed.Json.GetProperty("rootDirectory").GetString());
        }
        finally
        {
            SetMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task Disabling_keeps_a_bound_area_serving_and_enabling_restores_the_flag()
    {
        var (world, admin, account) = await StartAsync(fixture);
        await using var _ = world;
        var id = await CreateAreaAsync(admin, UniqueName());
        var tenant = await world.CreateTenantAsync();
        var assignment = AssignmentOf(world, out var scope);
        using var __ = scope;
        Assert.Equal(StorageAreaAssignmentOutcome.Assigned, (await assignment.AssignAsync(id, tenant.Tenant.Id, account.UserId, CancellationToken.None)).Outcome);
        var catalog = world.Factory.Services.GetRequiredService<StorageAreaCatalog>();
        await catalog.RefreshAsync(CancellationToken.None);

        var disabled = await EditAsync(admin, id, new { enabled = false });

        Assert.Equal(HttpStatusCode.OK, disabled.Status);
        Assert.False(disabled.Json.GetProperty("enabled").GetBoolean());
        Assert.Equal(1, disabled.Json.GetProperty("workspaceCount").GetInt32());
        Assert.True(disabled.Json.GetProperty("serving").GetBoolean());
        Assert.True(catalog.TryGetAreaForWorkspace(tenant.Tenant.Id.Value, out var bound));
        Assert.Equal(id, bound.Id);

        var enabled = await EditAsync(admin, id, new { enabled = true });
        Assert.Equal(HttpStatusCode.OK, enabled.Status);
        Assert.True(enabled.Json.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Delete_refuses_an_area_with_workspaces_and_removes_an_empty_one()
    {
        var (world, admin, account) = await StartAsync(fixture);
        await using var _ = world;
        var populated = await CreateAreaAsync(admin, UniqueName());
        var empty = await CreateAreaAsync(admin, UniqueName());
        var tenant = await world.CreateTenantAsync();
        var assignment = AssignmentOf(world, out var scope);
        using var __ = scope;
        await assignment.AssignAsync(populated, tenant.Tenant.Id, account.UserId, CancellationToken.None);

        var refused = await DeleteAsync(admin, populated);

        Assert.Equal(HttpStatusCode.Conflict, refused.Status);
        Assert.Equal("area_has_workspaces", refused.Json.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(admin, populated)).Status);

        var deleted = await DeleteAsync(admin, empty);
        Assert.Equal(HttpStatusCode.NoContent, deleted.Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(admin, empty)).Status);
        Assert.DoesNotContain(await ListAsync(admin), item => item.GetProperty("id").GetGuid() == empty);
        Assert.Equal(HttpStatusCode.NotFound, (await DeleteAsync(admin, Guid.NewGuid())).Status);
    }

    [Fact]
    public async Task Retarget_refuses_a_populated_area_and_canonicalizes_an_empty_one()
    {
        var (world, admin, account) = await StartAsync(fixture);
        await using var _ = world;
        var populatedRoot = NewDirectory("retarget-populated");
        var populated = await CreateAreaAsync(admin, UniqueName(), populatedRoot);
        var tenant = await world.CreateTenantAsync();
        var assignment = AssignmentOf(world, out var scope);
        using var __ = scope;
        await assignment.AssignAsync(populated, tenant.Tenant.Id, account.UserId, CancellationToken.None);
        var target = NewDirectory("retarget-target");

        var refused = await EditAsync(admin, populated, new { rootDirectory = target });

        Assert.Equal(HttpStatusCode.Conflict, refused.Status);
        Assert.Equal("area_has_workspaces", refused.Json.GetProperty("error").GetString());
        Assert.Equal(Path.GetFullPath(populatedRoot), (await GetAsync(admin, populated)).Json.GetProperty("rootDirectory").GetString());

        var empty = await CreateAreaAsync(admin, UniqueName());
        var real = NewDirectory("retarget-real");
        var alias = Path.Combine(_root, "retarget-alias");
        Directory.CreateSymbolicLink(alias, real);

        var moved = await EditAsync(admin, empty, new { rootDirectory = alias + "/" });

        Assert.Equal(HttpStatusCode.OK, moved.Status);
        Assert.Equal(Path.GetFullPath(real), moved.Json.GetProperty("rootDirectory").GetString());
    }

    [Theory]
    [InlineData("missing", "invalid_path")]
    [InlineData("file", "path_not_directory")]
    [InlineData("readonly", "path_not_writable")]
    [InlineData("unreadable", "invalid_path")]
    public async Task Edit_refuses_a_bad_path_with_the_create_contract_code(string kind, string expected)
    {
        var (world, admin, _) = await StartAsync(fixture);
        await using var _ = world;
        var id = await CreateAreaAsync(admin, UniqueName());
        string path;
        if (kind == "missing") path = Path.Combine(_root, "edit-missing");
        else if (kind == "file")
        {
            path = Path.Combine(_root, "edit-file");
            await File.WriteAllTextAsync(path, "x");
        }
        else path = NewDirectory("edit-" + kind);
        if (kind is "readonly" or "unreadable")
            SetMode(path, kind == "unreadable" ? UnixFileMode.None : UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var reply = await EditAsync(admin, id, new { rootDirectory = path });
            Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
            Assert.Equal(expected, reply.Json.GetProperty("error").GetString());
        }
        finally
        {
            if (kind is "readonly" or "unreadable") SetMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task Edit_refuses_a_missing_or_wrong_mount_source()
    {
        var (world, admin, _) = await StartAsync(fixture);
        await using var _ = world;
        var id = await CreateAreaAsync(admin, UniqueName());

        var missing = await EditAsync(admin, id, new { mountCheck = new { required = true } });
        Assert.Equal(HttpStatusCode.BadRequest, missing.Status);
        Assert.Equal("invalid_request", missing.Json.GetProperty("error").GetString());

        var wrong = await EditAsync(admin, id, new { mountCheck = new { required = true, source = "definitely-not-a-mount-source" } });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.Status);
        Assert.Equal("mount_mismatch", wrong.Json.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Edit_refuses_a_taken_name_root_and_nested_root_but_accepts_itself()
    {
        var (world, admin, _) = await StartAsync(fixture);
        await using var _ = world;
        var first = await CreateAreaAsync(admin, UniqueName("First"));
        var secondName = UniqueName("Second");
        var secondRoot = NewDirectory("edit-second");
        await CreateAreaAsync(admin, secondName, secondRoot);

        var sameName = await EditAsync(admin, first, new { name = secondName });
        Assert.Equal(HttpStatusCode.Conflict, sameName.Status);
        Assert.Equal("name_taken", sameName.Json.GetProperty("error").GetString());

        var sameRoot = await EditAsync(admin, first, new { rootDirectory = secondRoot });
        Assert.Equal(HttpStatusCode.Conflict, sameRoot.Status);
        Assert.Equal("root_taken", sameRoot.Json.GetProperty("error").GetString());

        var child = Path.Combine(secondRoot, "child");
        Directory.CreateDirectory(child);
        var nested = await EditAsync(admin, first, new { rootDirectory = child });
        Assert.Equal(HttpStatusCode.BadRequest, nested.Status);
        Assert.Equal("path_overlaps", nested.Json.GetProperty("error").GetString());

        var current = await GetAsync(admin, first);
        var unchanged = await EditAsync(admin, first, new
        {
            name = current.Json.GetProperty("name").GetString(),
            rootDirectory = current.Json.GetProperty("rootDirectory").GetString()
        });
        Assert.Equal(HttpStatusCode.OK, unchanged.Status);
    }

    [Fact]
    public async Task Lifecycle_actions_are_audited_with_the_admin_and_the_area_identifier()
    {
        var (world, admin, account) = await StartAsync(fixture);
        await using var _ = world;
        var id = await CreateAreaAsync(admin, UniqueName());
        Assert.Equal(HttpStatusCode.OK, (await EditAsync(admin, id, new { reservedFreeBytes = 100L })).Status);
        Assert.Equal(HttpStatusCode.OK, (await EditAsync(admin, id, new { enabled = false })).Status);
        Assert.Equal(HttpStatusCode.OK, (await EditAsync(admin, id, new { enabled = true })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync(admin, id)).Status);

        await using var context = fixture.CreatePlatformContext();
        var audits = await context.AuditEvents.Where(item => item.TargetId == id.ToString("D")).ToListAsync();
        var expected = new[]
        {
            "storage_area.created", "storage_area.updated", "storage_area.disabled", "storage_area.enabled", "storage_area.deleted"
        };
        Assert.Equal(expected.OrderBy(action => action), audits.Select(item => item.Action).OrderBy(action => action));
        Assert.All(audits, item => Assert.Equal(account.UserId, item.ActorUserId));
        Assert.All(audits, item => Assert.Equal("storage_area", item.TargetType));
    }

    [Fact]
    public async Task The_area_workspace_list_returns_the_bound_workspaces()
    {
        var (world, admin, account) = await StartAsync(fixture);
        await using var _ = world;
        var id = await CreateAreaAsync(admin, UniqueName());
        var tenant = await world.CreateTenantAsync();
        var assignment = AssignmentOf(world, out var scope);
        using var __ = scope;
        await assignment.AssignAsync(id, tenant.Tenant.Id, account.UserId, CancellationToken.None);

        var reply = await CallAsync(admin, HttpMethod.Get, $"{AreasPath}/{id}/workspaces");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var item = Assert.Single(reply.Json.GetProperty("items").EnumerateArray());
        Assert.Equal(tenant.Tenant.Id.Value, item.GetProperty("id").GetGuid());
        Assert.Equal(tenant.Tenant.Name, item.GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await CallAsync(admin, HttpMethod.Get, $"{AreasPath}/{Guid.NewGuid()}/workspaces")).Status);
    }

    private async Task<StorageAreaAdministrationService> AdministerAsync(StorageArea area, CentralStorageCapacityClient capacity)
    {
        await using (var context = fixture.CreatePlatformContext())
        {
            context.StorageAreas.Add(area);
            await context.SaveChangesAsync();
        }
        var catalog = new StorageAreaCatalog(fixture.Options, new StorageAreaCatalogOptions());
        var readiness = new StorageReadinessProbe(catalog, capacity.ProbeVolumes, TimeProvider.System,
            NullLogger<StorageReadinessProbe>.Instance);
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:Areas:MountInfoPath"] = Path.Combine(_root, "test-mountinfo")
        }).Build();
        var policy = new StorageAreaFolderPolicy(settings);
        return new StorageAreaAdministrationService(fixture.Options, catalog, readiness, TimeProvider.System,
            policy, settings, NullLogger<StorageAreaAdministrationService>.Instance);
    }

    [Fact]
    public async Task The_area_list_subtracts_upload_space_in_flight()
    {
        var root = NewDirectory("in-flight");
        var area = new StorageArea(Guid.NewGuid(), UniqueName(), root, "volume-" + Guid.NewGuid().ToString("N"), null, true, false, null, DateTimeOffset.UtcNow);
        var capacity = new CentralStorageCapacityClient(new BackupStorageOptions(),
            queryCapacity: _ => (1_000_000, 400_000, 600_000),
            areas: () => [CentralStorageAreas.CapacityRoot(area.ToEntry())],
            volumeIdentity: path => path);
        var administration = await AdministerAsync(area, capacity);

        Assert.Equal(550_000, (await administration.ListAsync(default)).Single(view => view.Id == area.Id).Capacity.AllocatableBytes);
        Assert.Equal(CentralSpaceDecision.Accepted,
            capacity.TryReserveUpload(new CentralStorageProvider(new CentralStorageOptions(root, "scope")), 250_000, out var lease));
        try
        {
            Assert.Equal(300_000, (await administration.ListAsync(default)).Single(view => view.Id == area.Id).Capacity.AllocatableBytes);
        }
        finally
        {
            lease!.Dispose();
        }
    }

    [Fact]
    public async Task An_area_with_a_missing_mount_shows_no_space()
    {
        var root = NewDirectory("not-a-mount");
        var area = new StorageArea(Guid.NewGuid(), UniqueName(), root, "volume-" + Guid.NewGuid().ToString("N"), null, true, true,
            "/dev/does-not-exist", DateTimeOffset.UtcNow);
        var capacity = new CentralStorageCapacityClient(new BackupStorageOptions(),
            queryCapacity: _ => (1_000_000, 400_000, 600_000), volumeIdentity: path => path);
        var administration = await AdministerAsync(area, capacity);

        var view = (await administration.ListAsync(default)).Single(item => item.Id == area.Id);

        Assert.False(view.Capacity.Available);
        Assert.Null(view.Capacity.FreeBytes);
        Assert.Equal(0, view.Capacity.AllocatableBytes);
        Assert.NotNull(view.Capacity.UnavailableReason);
    }

    [Fact]
    public async Task Mounted_folders_endpoint_is_platform_admin_only_and_lists_usable_and_unusable_mounts()
    {
        var usableDir = NewDirectory("mounted-usable");
        var mountInfoFile = Path.Combine(_root, "fake-mountinfo");
        await File.WriteAllLinesAsync(mountInfoFile,
        [
            "21 1 0:21 / / rw,relatime - overlay overlay rw",
            "22 21 0:5 / /proc rw,nosuid,nodev,noexec - proc proc rw",
            $"33 21 8:16 / {usableDir} rw,relatime - ext4 /dev/sdb1 rw",
            "34 21 8:17 / /mnt/nonexistent-ro ro,relatime - ext4 /dev/sdc1 ro"
        ]);
        var world = await AgentWorld.CreateAsync(fixture, configuration: new Dictionary<string, string?>
        {
            ["Storage:Areas:CatalogRefreshSeconds"] = "1",
            ["Storage:Areas:MountInfoPath"] = mountInfoFile
        });
        await using var _ = world;
        var adminAccount = await world.SeedUserAsync(platformAdmin: true);
        var admin = await world.SignInAsync(adminAccount);
        var tenant = await world.CreateTenantAsync();
        var forbidden = await CallAsync(tenant.Admin, HttpMethod.Get, $"{AreasPath}/mounted-folders");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.Status);

        var reply = await CallAsync(admin, HttpMethod.Get, $"{AreasPath}/mounted-folders");
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var items = reply.Json.GetProperty("items").EnumerateArray().ToArray();
        Assert.DoesNotContain(items, item => item.GetProperty("path").GetString() is "/" or "/proc");

        var roItem = Assert.Single(items, item => item.GetProperty("path").GetString() == "/mnt/nonexistent-ro");
        Assert.False(roItem.GetProperty("usable").GetBoolean());
        Assert.Equal("not_directory", roItem.GetProperty("unusableReason").GetString());
    }

    [Theory]
    [InlineData("product")]
    [InlineData("child")]
    [InlineData("parent")]
    [InlineData("root")]
    [InlineData("bind_mount")]
    [InlineData("symlink")]
    [InlineData("relative_config")]
    [InlineData("not_a_mount")]
    public async Task Storage_area_rule_refuses_product_folders_parents_bind_mounts_symlinks_and_relative_config(string kind)
    {
        var data = NewDirectory("data");
        var keys = Path.Combine(data, "dp-keys");
        var child = Path.Combine(keys, "nested");
        Directory.CreateDirectory(child);
        var bind = NewDirectory("bind-mount");
        var link = Path.Combine(_root, "keys-link");
        if (Directory.Exists(link)) Directory.Delete(link);
        Directory.CreateSymbolicLink(link, keys);
        var allowed = NewDirectory("allowed");
        var relativeDirectory = "bp-relative-dp-keys";
        var relativeKeys = Path.GetFullPath(relativeDirectory, AppContext.BaseDirectory);
        if (Directory.Exists(relativeKeys)) Directory.Delete(relativeKeys, recursive: true);
        Directory.CreateDirectory(relativeKeys);
        var relativeLink = Path.Combine(_root, "relative-keys-link");
        if (Directory.Exists(relativeLink)) Directory.Delete(relativeLink);
        Directory.CreateSymbolicLink(relativeLink, relativeKeys);

        var mountInfoFile = Path.Combine(_root, "rule-mountinfo");
        var lines = new List<string>
        {
            "21 1 0:21 / / rw,relatime - overlay overlay rw",
            $"32 21 8:1 / {data} rw,relatime - ext4 /dev/sda1 rw",
            $"34 21 8:1 /dp-keys {bind} rw,relatime - ext4 /dev/sda1 rw"
        };
        if (kind != "not_a_mount") lines.Add($"33 21 8:16 / {_root} rw,relatime - ext4 /dev/sdb1 rw");
        await File.WriteAllLinesAsync(mountInfoFile, lines);

        try
        {
            var configuration = new Dictionary<string, string?>
            {
                ["Storage:Areas:CatalogRefreshSeconds"] = "1",
                ["Storage:Areas:MountInfoPath"] = mountInfoFile,
                ["Secrets:DataProtection:KeysDirectory"] = kind == "relative_config" ? relativeDirectory : keys
            };
            var world = await AgentWorld.CreateAsync(fixture, configuration: configuration);
            await using var _ = world;
            var admin = await world.SignInAsync(await world.SeedUserAsync(platformAdmin: true));

            var candidate = kind switch
            {
                "product" => keys,
                "child" => child,
                "parent" => data,
                "root" => "/",
                "bind_mount" => bind,
                "symlink" => link,
                "relative_config" => relativeLink,
                _ => allowed
            };

            if (kind == "not_a_mount")
            {
                var refusedAllowed = await CreateAsync(admin, new { name = UniqueName("Allowed"), rootDirectory = allowed });
                Assert.Equal(HttpStatusCode.BadRequest, refusedAllowed.Status);
                Assert.Equal("path_not_allowed", refusedAllowed.Json.GetProperty("error").GetString());
            }
            else
            {
                var created = await CreateAsync(admin, new { name = UniqueName("Allowed"), rootDirectory = allowed });
                Assert.Equal(HttpStatusCode.Created, created.Status);
                var areaId = created.Json.GetProperty("id").GetGuid();
                var refusedEdit = await CallAsync(admin, HttpMethod.Put, $"{AreasPath}/{areaId}", new { rootDirectory = candidate });
                Assert.Equal(HttpStatusCode.BadRequest, refusedEdit.Status);
                Assert.Equal("path_not_allowed", refusedEdit.Json.GetProperty("error").GetString());
            }

            var refusedCreate = await CreateAsync(admin, new { name = UniqueName("Refused"), rootDirectory = candidate });
            Assert.Equal(HttpStatusCode.BadRequest, refusedCreate.Status);
            Assert.Equal("path_not_allowed", refusedCreate.Json.GetProperty("error").GetString());

            var listed = await CallAsync(admin, HttpMethod.Get, $"{AreasPath}/mounted-folders");
            Assert.Equal(HttpStatusCode.OK, listed.Status);
            var items = listed.Json.GetProperty("items").EnumerateArray().ToArray();
            var forbiddenMounts = kind == "relative_config"
                ? new HashSet<string>([relativeKeys, relativeLink], StringComparer.Ordinal)
                : new HashSet<string>([keys, data, bind, _root], StringComparer.Ordinal);
            Assert.DoesNotContain(items, item => forbiddenMounts.Contains(item.GetProperty("path").GetString() ?? ""));
            if (kind == "relative_config") Assert.Contains(items, item => item.GetProperty("path").GetString() == _root);
            else Assert.Empty(items);
        }
        finally
        {
            if (Directory.Exists(relativeKeys)) Directory.Delete(relativeKeys, recursive: true);
        }
    }
}
