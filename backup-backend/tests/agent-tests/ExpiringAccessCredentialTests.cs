using BackupPlatform.Agent.Transport;
using BackupPlatform.Contracts.Backups;
using Microsoft.Extensions.Time.Testing;

namespace BackupPlatform.AgentTests;

public sealed class ExpiringAccessCredentialTests
{
    [Fact]
    public async Task Reuses_the_grant_until_its_expiry_and_fetches_again_afterwards()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var fetches = 0;
        var initial = new TaskStorageAccessResponse
        {
            ProviderType = "smb", Username = "user-1", Password = "pass-1", ExpiresAt = clock.GetUtcNow().AddMinutes(5)
        };
        var source = new ExpiringAccessCredential(_ =>
        {
            fetches++;
            return Task.FromResult(initial with { Username = $"user-{fetches + 1}", Password = $"pass-{fetches + 1}" });
        }, clock, initial);

        Assert.Equal("user-1", (await source.GetAsync(default)).Username);
        clock.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal("user-1", (await source.GetAsync(default)).Username);
        Assert.Equal(0, fetches);
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal("user-2", (await source.GetAsync(default)).Username);
        Assert.Equal(1, fetches);
    }

    [Fact]
    public async Task A_grant_without_an_expiry_is_reused()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var fetches = 0;
        var source = new ExpiringAccessCredential(_ =>
        {
            fetches++;
            return Task.FromResult(new TaskStorageAccessResponse { ProviderType = "smb", Username = "user", Password = "pass" });
        }, clock, new TaskStorageAccessResponse { ProviderType = "smb", Username = "user", Password = "pass" });

        clock.Advance(TimeSpan.FromDays(1));
        await source.GetAsync(default);
        Assert.Equal(0, fetches);
    }
}
