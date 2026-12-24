using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using BackupPlatform.Api.Health;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BackupPlatform.IntegrationTests;

public sealed class HealthEndpointIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task Liveness_is_anonymous_and_reports_the_process_without_a_dependency()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        using var response = await world.Anonymous.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var body = AgentWorld.ReadJson(response);
        Assert.Equal("ok", body.GetProperty("status").GetString());
        var check = Assert.Single(body.GetProperty("checks").EnumerateArray());
        Assert.Equal("process", check.GetProperty("code").GetString());
        Assert.Equal("pass", check.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Readiness_is_anonymous_and_reports_a_healthy_database_and_schema()
    {
        await using var world = await WorldWithConnections(fixture, fixture.ConnectionString, fixture.OwnerConnectionString);
        using var response = await world.Anonymous.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var body = AgentWorld.ReadJson(response);
        Assert.Equal("degraded", body.GetProperty("status").GetString());
        var checks = Checks(body);
        Assert.Equal("pass", checks["database"]);
        Assert.Equal("pass", checks["migrations"]);
        var storage = body.GetProperty("checks").EnumerateArray().Single(check => check.GetProperty("code").GetString() == "storage");
        Assert.Equal("degraded", storage.GetProperty("outcome").GetString());
        Assert.Equal(["no_area_configured"], storage.GetProperty("codes").EnumerateArray().Select(code => code.GetString()));
    }

    [Fact]
    public async Task Readiness_fails_with_the_database_code_when_the_database_is_down()
    {
        var unavailable = UnavailableConnection();
        await using var world = await WorldWithConnections(fixture, unavailable, unavailable);
        using var live = await world.Anonymous.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        using var response = await world.Anonymous.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        var body = AgentWorld.ReadJson(response);
        Assert.Equal("degraded", body.GetProperty("status").GetString());
        Assert.Equal("fail", Checks(body)["database"]);
        Assert.DoesNotContain("Npgsql", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("127.0.0.1", text, StringComparison.Ordinal);
        Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task<AgentWorld> WorldWithConnections(PostgreSqlFixture fixture, string runtime, string migration) =>
        await AgentWorld.CreateAsync(fixture, configureServices: services =>
        {
            services.RemoveAll<HealthProbeSettings>();
            services.AddSingleton(new HealthProbeSettings(runtime, migration));
        });

    internal static Dictionary<string, string?> Checks(JsonElement body) =>
        body.GetProperty("checks").EnumerateArray().ToDictionary(
            check => check.GetProperty("code").GetString()!,
            check => check.GetProperty("outcome").GetString());

    internal static string UnavailableConnection()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return $"Host=127.0.0.1;Port={port};Database=unavailable;Username=unavailable;Password=unavailable;Timeout=2";
    }
}
