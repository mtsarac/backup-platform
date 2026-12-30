using System.Net;
using BackupPlatform.Contracts.Flags;
using BackupPlatform.IntegrationTests.Storage.Connections;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BackupPlatform.IntegrationTests;

public sealed class FeatureFlagsApiIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static readonly Feature[] Off = [Features.Sms, Features.ReplicaRepair];

    [Fact]
    public async Task A_disabled_feature_is_reported_off_and_its_routes_answer_404()
    {
        await using var env = await StorageConnectionApiIntegrationTests.ApiWorld.CreateAsync(fixture,
            configuration: Off.ToDictionary(feature => $"Features:{feature.Key}", feature => (string?)"false"));

        var features = AgentWorld.ReadJson(await env.Admin.GetAsync("/api/features"));
        Assert.All(Off, feature => Assert.False(features.GetProperty(feature.Key).GetBoolean()));

        var artifact = Guid.NewGuid();
        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Post, env.TenantRoot + "/notifications/channels", new { kind = "sms", name = "Mobile", target = "+15551234567" }),
            (HttpMethod.Post, $"{env.TenantRoot}/backup-artifacts/{artifact}/repairs", new { }),
            (HttpMethod.Get, $"{env.TenantRoot}/backup-artifacts/{artifact}/repairs", null),
        })
        {
            using var response = await env.Admin.SendAsync(method, path, body);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{method} {path} answered {(int)response.StatusCode} while off");
        }

    }

    [Fact]
    public async Task Existing_sms_channels_are_hidden_and_inaccessible_until_reenabled()
    {
        var enabled = true;
        await using var env = await StorageConnectionApiIntegrationTests.ApiWorld.CreateAsync(fixture, configureServices: services =>
        {
            services.RemoveAll<FeatureFlags>();
            services.AddSingleton(new FeatureFlags(key => key is "sms" ? enabled : true));
        });
        var channels = env.TenantRoot + "/notifications/channels";
        using var createdChannel = await env.Admin.SendAsync(HttpMethod.Post, channels, new { kind = "sms", name = "Mobile", target = "+15551234567" });
        Assert.Equal(HttpStatusCode.Created, createdChannel.StatusCode);
        var channelId = AgentWorld.ReadJson(createdChannel).GetProperty("id").GetGuid();
        var platform = await env.PlatformAdminAsync();

        enabled = false;
        using var channelList = await env.Admin.GetAsync(channels);
        Assert.DoesNotContain(channelId.ToString(), await channelList.Content.ReadAsStringAsync());
        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Get, $"{channels}/{channelId}", null),
            (HttpMethod.Put, $"{channels}/{channelId}", new { name = "changed" }),
            (HttpMethod.Post, $"{channels}/{channelId}/test", null),
            (HttpMethod.Delete, $"{channels}/{channelId}", null)
        })
        {
            using var response = await env.Admin.SendAsync(method, path, body);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        enabled = true;
        using var restoredChannel = await env.Admin.GetAsync($"{channels}/{channelId}");
        Assert.Equal(HttpStatusCode.OK, restoredChannel.StatusCode);
        Assert.Equal("Mobile", AgentWorld.ReadJson(restoredChannel).GetProperty("name").GetString());
    }

    [Fact]
    public async Task Every_feature_but_repair_is_off_by_default()
    {
        await using var env = await StorageConnectionApiIntegrationTests.ApiWorld.CreateAsync(fixture,
            configuration: Features.All.ToDictionary(feature => $"Features:{feature.Key}", feature => (string?)null));
        var features = AgentWorld.ReadJson(await env.Admin.GetAsync("/api/features"));
        Assert.All(Features.All, feature => Assert.Equal(feature == Features.ReplicaRepair, features.GetProperty(feature.Key).GetBoolean()));
    }
}
