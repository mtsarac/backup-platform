using System.Net;
using System.Text.Json;
using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Health;
using BackupPlatform.Api.Storage;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.IntegrationTests;

public sealed class HealthStorageReadinessIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>, IAsyncLifetime, IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("bp-ready-").FullName;

    public Task InitializeAsync() => fixture.ExecuteAsync("DELETE FROM storage_areas");

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private Task<AgentWorld> WorldAsync(Action<IServiceCollection>? configure = null) =>
        AgentWorld.CreateAsync(fixture, configureServices: services =>
        {
            services.RemoveAll<HealthProbeSettings>();
            services.AddSingleton(new HealthProbeSettings(fixture.ConnectionString, fixture.OwnerConnectionString));
            configure?.Invoke(services);
        });

    private string NewDirectory(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body, string Text)> ReadyAsync(AgentWorld world)
    {
        using var response = await world.Anonymous.GetAsync("/health/ready");
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        return (response.StatusCode, document.RootElement.Clone(), text);
    }

    private static JsonElement Storage(JsonElement body) =>
        body.GetProperty("checks").EnumerateArray().Single(check => check.GetProperty("code").GetString() == "storage");

    private static string[] Codes(JsonElement body) =>
        Storage(body).GetProperty("codes").EnumerateArray().Select(code => code.GetString()!).ToArray();

    [Fact]
    public async Task Zero_areas_is_ready_with_no_area_configured()
    {
        await using var world = await WorldAsync();

        var (status, body, _) = await ReadyAsync(world);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("degraded", body.GetProperty("status").GetString());
        Assert.Equal("degraded", Storage(body).GetProperty("outcome").GetString());
        Assert.Equal(["no_area_configured"], Codes(body));
    }

    [Fact]
    public async Task One_usable_and_one_missing_area_is_ready_and_degraded()
    {
        await using var world = await WorldAsync();
        var usable = NewDirectory("usable");
        await world.SeedStorageAreaAsync(usable);
        await world.SeedStorageAreaAsync(Path.Combine(_root, "missing"));

        var (status, body, text) = await ReadyAsync(world);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("degraded", body.GetProperty("status").GetString());
        Assert.Equal("degraded", Storage(body).GetProperty("outcome").GetString());
        Assert.Contains("usable", Codes(body));
        Assert.Contains("unavailable", Codes(body));
        Assert.DoesNotContain(usable, text, StringComparison.Ordinal);
        Assert.DoesNotContain(_root, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task All_areas_missing_is_not_ready()
    {
        await using var world = await WorldAsync();
        await world.SeedStorageAreaAsync(Path.Combine(_root, "one"));
        await world.SeedStorageAreaAsync(Path.Combine(_root, "two"));

        var (status, body, _) = await ReadyAsync(world);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal("fail", Storage(body).GetProperty("outcome").GetString());
        Assert.Equal(["unavailable"], Codes(body));
    }

    [Fact]
    public async Task All_areas_disabled_with_one_usable_area_is_ready_with_no_enabled_area()
    {
        await using var world = await WorldAsync();
        await world.SeedStorageAreaAsync(NewDirectory("drained"), enabled: false);

        var (status, body, _) = await ReadyAsync(world);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("degraded", Storage(body).GetProperty("outcome").GetString());
        Assert.Equal(["no_enabled_area", "usable"], Codes(body));
    }

    [Fact]
    public async Task All_areas_disabled_and_none_usable_is_not_ready()
    {
        await using var world = await WorldAsync();
        await world.SeedStorageAreaAsync(Path.Combine(_root, "drained-missing"), enabled: false);

        var (status, body, _) = await ReadyAsync(world);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal("fail", Storage(body).GetProperty("outcome").GetString());
        Assert.Equal(["no_enabled_area", "unavailable"], Codes(body));
    }

    [Fact]
    public async Task A_disabled_area_is_reported_and_does_not_gate_readiness()
    {
        await using var world = await WorldAsync();
        await world.SeedStorageAreaAsync(NewDirectory("enabled"));
        await world.SeedStorageAreaAsync(Path.Combine(_root, "disabled-missing"), enabled: false);

        var (status, body, _) = await ReadyAsync(world);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("degraded", Storage(body).GetProperty("outcome").GetString());
        Assert.Contains("usable", Codes(body));
        Assert.Contains("unavailable", Codes(body));
    }

    [Fact]
    public async Task All_enabled_areas_broken_is_not_ready_even_when_a_disabled_area_works()
    {
        await using var world = await WorldAsync();
        await world.SeedStorageAreaAsync(Path.Combine(_root, "enabled-missing"));
        await world.SeedStorageAreaAsync(NewDirectory("disabled-usable"), enabled: false);

        var (status, body, _) = await ReadyAsync(world);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal("fail", Storage(body).GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task A_mount_that_is_missing_is_unavailable()
    {
        await using var world = await WorldAsync();
        var root = NewDirectory("not-a-mount");
        await using (var context = fixture.CreatePlatformContext())
        {
            context.StorageAreas.Add(new StorageArea(Guid.NewGuid(), "Mount area", root, "device:test", null, true, true, "expected-source", DateTimeOffset.UnixEpoch));
            await context.SaveChangesAsync();
        }
        await world.Factory.Services.GetRequiredService<StorageAreaCatalog>().RefreshAsync(CancellationToken.None);

        var (status, body, text) = await ReadyAsync(world);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal(["unavailable"], Codes(body));
        Assert.DoesNotContain("not_mount", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_full_disk_is_degraded_and_still_available()
    {
        await using var world = await WorldAsync(services =>
        {
            services.RemoveAll<CentralStorageCapacityClient>();
            services.AddSingleton(provider => new CentralStorageCapacityClient(
                provider.GetRequiredService<BackupStorageOptions>(),
                queryCapacity: _ => (1000, 1000, 0),
                areas: () => provider.GetRequiredService<IStorageAreaCatalog>().Areas.Select(CentralStorageAreas.CapacityRoot).ToList(),
                logger: provider.GetRequiredService<ILogger<CentralStorageCapacityClient>>()));
        });
        await world.SeedStorageAreaAsync(NewDirectory("full"));

        var (status, body, _) = await ReadyAsync(world);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("degraded", Storage(body).GetProperty("outcome").GetString());
        Assert.Equal(["out_of_space", "usable"], Codes(body));
    }

    [Fact]
    public async Task The_anonymous_body_carries_no_area_name_path_mount_source_or_exception_text()
    {
        await using var world = await WorldAsync();
        var name = "Private area " + Guid.NewGuid().ToString("N");
        var root = NewDirectory("private-" + Guid.NewGuid().ToString("N"));
        await using (var context = fixture.CreatePlatformContext())
        {
            context.StorageAreas.Add(new StorageArea(Guid.NewGuid(), name, root, "device:private", null, true, true, "private-mount-source", DateTimeOffset.UnixEpoch));
            await context.SaveChangesAsync();
        }
        await world.Factory.Services.GetRequiredService<StorageAreaCatalog>().RefreshAsync(CancellationToken.None);

        var (status, _, text) = await ReadyAsync(world);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.DoesNotContain(name, text, StringComparison.Ordinal);
        Assert.DoesNotContain(root, text, StringComparison.Ordinal);
        Assert.DoesNotContain("private-mount-source", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Exception", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Npgsql", text, StringComparison.OrdinalIgnoreCase);
    }
}
