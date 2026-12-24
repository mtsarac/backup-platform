using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Mvc.Testing;

namespace BackupPlatform.IntegrationTests;

public sealed class AuthApiFactoryReleaseTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_disposed_test_host_is_released_from_memory(bool derived)
    {
        var hosts = new List<WeakReference>();
        for (var i = 0; i < 4; i++) hosts.Add(await RunHostAsync(derived));

        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (hosts.Count(host => host.IsAlive) > 1 && !patience.IsCancellationRequested)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(100);
        }

        Assert.InRange(hosts.Count(host => host.IsAlive), 0, 1);
    }

    [Fact]
    public async Task A_pipeline_without_the_rate_limiter_is_reported_at_disposal()
    {
        var limiters = new TestHostRateLimiters();
        limiters.Watch(_ => Task.CompletedTask);

        await Assert.ThrowsAsync<InvalidOperationException>(() => limiters.DisposeAsync().AsTask());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task<WeakReference> RunHostAsync(bool derived)
    {
        await using var factory = new AuthApiFactory(fixture.ConnectionString);
        await using var variant = derived ? factory.WithWebHostBuilder(_ => { }) : null;
        WebApplicationFactory<Program> host = variant ?? (WebApplicationFactory<Program>)factory;
        using var client = host.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        using var response = await client.PostAsync("/api/auth/passkeys/login/options", null);
        Assert.NotEqual(HttpStatusCode.NotFound, response.StatusCode);
        return new WeakReference(host.Services);
    }
}
