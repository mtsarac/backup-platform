using System.Runtime.CompilerServices;

namespace BackupPlatform.IntegrationTests;

public sealed class AuthApiFactoryReleaseTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task A_disposed_test_host_is_released_from_memory()
    {
        var hosts = new List<WeakReference>();
        for (var i = 0; i < 4; i++) hosts.Add(await RunHostAsync());

        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (hosts.Count(host => host.IsAlive) > 1 && !patience.IsCancellationRequested)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(100);
        }

        Assert.InRange(hosts.Count(host => host.IsAlive), 0, 1);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task<WeakReference> RunHostAsync()
    {
        await using var factory = new AuthApiFactory(fixture.ConnectionString);
        using var browser = factory.CreateBrowser();
        using var response = await browser.GetAsync("/api/auth/session");
        response.EnsureSuccessStatusCode();
        return new WeakReference(factory.Services);
    }
}
