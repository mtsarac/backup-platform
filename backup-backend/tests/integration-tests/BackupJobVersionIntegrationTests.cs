using System.Net;
using System.Text.Json;
using BackupPlatform.Contracts.Backups;
using Xunit;

namespace BackupPlatform.IntegrationTests;

public sealed class BackupJobVersionIntegrationTests(PostgreSqlFixture database) : IClassFixture<PostgreSqlFixture>
{
    private static async Task<string> VersionAsync(BrowserSession session, string path)
    {
        using var response = await session.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return AgentWorld.ReadJson(response).GetProperty("version").GetString()!;
    }

    [Fact]
    public async Task SameVersionTwice_ReturnsConflictAndChangesNothing()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(database);
        var job = await scenario.CreateJobAsync();
        var path = $"{scenario.Root}/backup-jobs/{job}";
        var version = await VersionAsync(scenario.Admin, path);
        Assert.False(string.IsNullOrWhiteSpace(version));

        var body = new
        {
            name = "Renamed once",
            agentId = scenario.Agent.AgentId,
            configuration = new BackupExecutionConfiguration
            {
                Database = "master", Host = "sql-server", IntegratedSecurity = true,
                Destinations = [BackupTestDestinations.Local(location: "Backend")], EncryptionPolicy = "Off"
            },
            version
        };
        using var first = await scenario.Admin.SendAsync(HttpMethod.Put, path, body, includeVersion: false);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var nextVersion = await VersionAsync(scenario.Admin, path);
        Assert.NotEqual(version, nextVersion);

        using var repeat = await scenario.Admin.SendAsync(HttpMethod.Put, path, body, includeVersion: false);
        Assert.Equal(HttpStatusCode.Conflict, repeat.StatusCode);
        Assert.Equal("setting_changed", AgentWorld.ReadJson(repeat).GetProperty("error").GetString());

        using var after = await scenario.Admin.GetAsync(path);
        var current = AgentWorld.ReadJson(after);
        Assert.Equal("Renamed once", current.GetProperty("name").GetString());
        Assert.Equal(nextVersion, current.GetProperty("version").GetString());
    }

    [Fact]
    public async Task DifferentSettingsInSequence_BothSucceedWithVersionsFromAnswers()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(database);
        var job = await scenario.CreateJobAsync();
        var path = $"{scenario.Root}/backup-jobs/{job}";
        var version = await VersionAsync(scenario.Admin, path);

        var config = new BackupExecutionConfiguration
        {
            Database = "master", Host = "sql-server", IntegratedSecurity = true,
            Destinations = [BackupTestDestinations.Local(location: "Backend")], EncryptionPolicy = "Off"
        };
        using var source = await scenario.Admin.SendAsync(HttpMethod.Put, path,
            new { name = "Source renamed", agentId = scenario.Agent.AgentId, configuration = config, version }, includeVersion: false);
        Assert.Equal(HttpStatusCode.OK, source.StatusCode);
        version = await VersionAsync(scenario.Admin, path);

        using var plan = await scenario.Admin.SendAsync(HttpMethod.Put, $"{path}/plan",
            new { entries = new[] { new { backupType = "Full", schedule = new { cronExpression = "0 3 * * *", timeZone = "UTC", missedRunGraceSeconds = 1800 } } }, version }, includeVersion: false);
        Assert.Equal(HttpStatusCode.OK, plan.StatusCode);
        version = await VersionAsync(scenario.Admin, path);

        using var retention = await scenario.Admin.SendAsync(HttpMethod.Put, $"{path}/retention",
            new { enabled = true, keepForSeconds = 864000.0, deleteGracePeriodSeconds = 3600.0, version }, includeVersion: false);
        Assert.Equal(HttpStatusCode.OK, retention.StatusCode);
        version = await VersionAsync(scenario.Admin, path);

        using var speed = await scenario.Admin.SendAsync(HttpMethod.Put, $"{scenario.Root}/upload-bandwidth/jobs/{job}",
            new { bytesPerSecond = (long?)1048576, version }, includeVersion: false);
        Assert.Equal(HttpStatusCode.OK, speed.StatusCode);

        using var after = await scenario.Admin.GetAsync(path);
        var current = AgentWorld.ReadJson(after);
        Assert.Equal("Source renamed", current.GetProperty("name").GetString());
        Assert.Equal(864000.0, current.GetProperty("retention").GetProperty("keepForSeconds").GetDouble());
    }

    [Theory]
    [InlineData("job")]
    [InlineData("plan")]
    [InlineData("retention")]
    [InlineData("speed")]
    public async Task MissingVersion_ReturnsBadRequest(string target)
    {
        await using var scenario = await BackupApiScenario.CreateAsync(database);
        var job = await scenario.CreateJobAsync();
        var path = target switch
        {
            "plan" => $"{scenario.Root}/backup-jobs/{job}/plan",
            "retention" => $"{scenario.Root}/backup-jobs/{job}/retention",
            "speed" => $"{scenario.Root}/upload-bandwidth/jobs/{job}",
            _ => $"{scenario.Root}/backup-jobs/{job}"
        };
        object body = target switch
        {
            "plan" => new { entries = new[] { new { backupType = "Full", schedule = new { cronExpression = "0 3 * * *", timeZone = "UTC", missedRunGraceSeconds = 1800 } } } },
            "retention" => new { enabled = true, keepForSeconds = 864000.0, deleteGracePeriodSeconds = 3600.0 },
            "speed" => new { bytesPerSecond = (long?)1048576 },
            _ => new
            {
                name = "Changed", agentId = scenario.Agent.AgentId,
                configuration = new BackupExecutionConfiguration
                {
                    Database = "master", Host = "sql-server", IntegratedSecurity = true,
                    Destinations = [BackupTestDestinations.Local(location: "Backend")], EncryptionPolicy = "Off"
                }
            }
        };
        using var response = await scenario.Admin.SendAsync(HttpMethod.Put, path, body, includeVersion: false);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = AgentWorld.ReadJson(response);
        Assert.Equal("version_required", error.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("message").GetString()));
    }

    [Fact]
    public async Task StaleVersionOnPlanAndRetention_ReturnsConflictAndChangesNothing()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(database);
        var job = await scenario.CreateJobAsync();
        var path = $"{scenario.Root}/backup-jobs/{job}";
        var version = await VersionAsync(scenario.Admin, path);
        var plan = new { entries = new[] { new { backupType = "Full", schedule = new { cronExpression = "0 3 * * *", timeZone = "UTC", missedRunGraceSeconds = 1800 } } }, version };
        using var first = await scenario.Admin.SendAsync(HttpMethod.Put, $"{path}/plan", plan, includeVersion: false);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var second = await scenario.Admin.SendAsync(HttpMethod.Put, $"{path}/plan",
            new { entries = new[] { new { backupType = "Full", schedule = new { cronExpression = "0 4 * * *", timeZone = "UTC", missedRunGraceSeconds = 1800 } } }, version }, includeVersion: false);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("setting_changed", AgentWorld.ReadJson(second).GetProperty("error").GetString());

        using var after = await scenario.Admin.GetAsync(path);
        Assert.Equal("0 3 * * *", AgentWorld.ReadJson(after).GetProperty("plan").GetProperty("entries")[0].GetProperty("schedule").GetProperty("cronExpression").GetString());

        using var staleRetention = await scenario.Admin.SendAsync(HttpMethod.Put, $"{path}/retention",
            new { enabled = true, keepForSeconds = 864000.0, deleteGracePeriodSeconds = 3600.0, version }, includeVersion: false);
        Assert.Equal(HttpStatusCode.Conflict, staleRetention.StatusCode);
    }

    [Fact]
    public async Task TransportFirstSetupWithoutVersionSucceedsAndConcurrentFirstSetupConflicts()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(database);
        var platform = await scenario.World.SignInAsync(await scenario.World.SeedUserAsync(platformAdmin: true));
        var body = new { enabled = true, host = "127.0.0.1", port = 2525, security = "none", fromAddress = "alerts@example.com", fromName = "Alerts" };
        foreach (var key in new[] { "email", "webhook" })
        {
            var path = $"/api/platform/notification-transports/{key}";
            var webhook = new { enabled = true, endpoint = "https://hooks.example.test/alerts", authentication = "none" };
            object firstBody = key == "email" ? body : webhook;
            using var first = await platform.SendAsync(HttpMethod.Put, path, firstBody, includeVersion: false);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            var version = AgentWorld.ReadJson(first).GetProperty("version").GetString();
            Assert.False(string.IsNullOrWhiteSpace(version));

            using var concurrent = await platform.SendAsync(HttpMethod.Put, path, firstBody, includeVersion: false);
            Assert.Equal(HttpStatusCode.Conflict, concurrent.StatusCode);
            Assert.Equal("setting_changed", AgentWorld.ReadJson(concurrent).GetProperty("error").GetString());

            using var stale = await platform.SendAsync(HttpMethod.Put, path, new { Enabled = false, version = "0" }, includeVersion: false);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

            using var current = await platform.SendAsync(HttpMethod.Put, path,
                key == "email" ? new { enabled = true, host = "127.0.0.1", port = 2526, security = "none", fromAddress = "alerts@example.com", fromName = "Alerts", version } : new { enabled = true, endpoint = "https://hooks.example.test/alerts", authentication = "none", version }, includeVersion: false);
            Assert.Equal(HttpStatusCode.OK, current.StatusCode);
        }
    }
    [Theory]
    [InlineData("job")]
    [InlineData("plan")]
    [InlineData("retention")]
    [InlineData("speed")]
    public async Task JobOfAnotherWorkspace_ReturnsNotFoundForAnyVersion(string target)
    {
        await using var scenario = await BackupApiScenario.CreateAsync(database);
        var foreign = await scenario.World.CreateTenantAsync();
        var jobId = await scenario.CreateJobAsync();
        var current = await VersionAsync(scenario.Admin, $"{scenario.Root}/backup-jobs/{jobId}");
        var path = target switch
        {
            "plan" => $"{scenario.Root}/backup-jobs/{jobId}/plan",
            "retention" => $"{scenario.Root}/backup-jobs/{jobId}/retention",
            "speed" => $"{scenario.Root}/upload-bandwidth/jobs/{jobId}",
            _ => $"{scenario.Root}/backup-jobs/{jobId}"
        };
        foreach (var version in new[] { "0", current })
        {
            object body = target switch
            {
                "plan" => new { entries = new[] { new { backupType = "Full", schedule = new { cronExpression = "0 3 * * *", timeZone = "UTC", missedRunGraceSeconds = 1800 } } }, version },
                "retention" => new { enabled = true, keepForSeconds = 864000.0, deleteGracePeriodSeconds = 3600.0, version },
                "speed" => new { bytesPerSecond = (long?)1048576, version },
                _ => new
                {
                    name = "Changed", agentId = scenario.Agent.AgentId, version,
                    configuration = new BackupExecutionConfiguration
                    {
                        Database = "master", Host = "sql-server", IntegratedSecurity = true,
                        Destinations = [BackupTestDestinations.Local(location: "Backend")], EncryptionPolicy = "Off"
                    }
                }
            };
            using var response = await foreign.Admin.SendAsync(HttpMethod.Put, path, body, includeVersion: false);
            Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound,
                $"Foreign workspace got {response.StatusCode}, expected 403 or 404, never 409.");
        }
    }
    [Fact]
    public async Task ConcurrentSpeedLimitSavesWithOneVersion_OnlyOneSucceeds()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(database);
        var job = await scenario.CreateJobAsync();
        var version = await VersionAsync(scenario.Admin, $"{scenario.Root}/backup-jobs/{job}");
        var path = $"{scenario.Root}/upload-bandwidth/jobs/{job}";
        var responses = await Task.WhenAll(Enumerable.Range(1, 6).Select(index =>
            scenario.Admin.SendAsync(HttpMethod.Put, path, new { bytesPerSecond = (long?)index * 1048576, version }, includeVersion: false)));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        Assert.Equal(5, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));
        foreach (var response in responses) response.Dispose();
    }
}
