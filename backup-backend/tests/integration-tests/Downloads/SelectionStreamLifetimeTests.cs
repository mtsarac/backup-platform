using System.Net;
using System.Runtime.CompilerServices;
using BackupPlatform.Api.Downloads;
using BackupPlatform.Domain.Downloads;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace BackupPlatform.IntegrationTests;

public sealed class SelectionStreamLifetimeTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task EvictedIndexesAreCollectibleWhileDifferentSelectionDownloadsRemainOpen()
    {
        var cache = new BackupArchiveIndexCache(maxBytes: 1);
        await using var first = await FileBackupScenario.CreateAsync(fixture, true, 128, services => services.AddSingleton(cache));
        await using var second = await FileBackupScenario.CreateAsync(fixture, true, 128, services => services.AddSingleton(cache));
        await using var third = await FileBackupScenario.CreateAsync(fixture, true, 128, services => services.AddSingleton(cache));
        var held = new List<(Task Transfer, BlockingResponse Body, WeakReference Index)>();
        try
        {
            foreach (var scenario in new[] { first, second, third })
            {
                var (session, _) = await PrepareAsync(scenario);
                var index = ObserveIndex(cache, session);
                var body = new BlockingResponse();
                held.Add((TransferAsync(scenario, session, body), body, index));
                await body.Started.WaitAsync(TimeSpan.FromSeconds(10));
            }
            using var freshList = await first.Admin.SendAsync(HttpMethod.Post, first.ArtifactPath + "/files/list", new { path = "" });
            Assert.Equal(HttpStatusCode.OK, freshList.StatusCode);
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            Assert.All(held, item =>
            {
                Assert.False(item.Transfer.IsCompleted);
                Assert.False(item.Index.IsAlive);
            });
        }
        finally
        {
            foreach (var (_, body, _) in held) body.Release();
            await Task.WhenAll(held.Select(item => item.Transfer));
            foreach (var (_, body, _) in held) await body.DisposeAsync();
        }
        Assert.All(held, item => Assert.Equal(first.BigBytes, item.Body.ToArray()));
    }

    [Fact]
    public async Task ColdSelectionRetainsItsSessionWhenTheLoadSlotTimesOut()
    {
        var cache = new BackupArchiveIndexCache(maxBytes: 1);
        var gate = new BackupArchiveLoadGate(TimeSpan.FromMilliseconds(100));
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128, services =>
        {
            services.AddSingleton(cache);
            services.AddSingleton(gate);
        });
        var (session, url) = await PrepareAsync(scenario);
        await cache.GetOrLoadAsync("other-backup",
            token => BackupArchive.LoadIndexAsync(new MemoryStream(scenario.ZipBytes), false, null, token), default);
        Assert.False(cache.TryGet(BackupArchiveAccess.CacheKey(session.TenantId, session.ArtifactId, session.Checksum), out _));

        using (await gate.EnterAsync("other-tenant", default))
        {
            using var busy = await scenario.Admin.GetAsync(url);
            Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
            Assert.Equal("try_again_later", AgentWorld.ReadJson(busy).GetProperty("error").GetString());
            var ready = (await scenario.Store().GetAsync(scenario.TenantId, session.Id, default))!;
            Assert.Equal(DownloadState.Ready, ready.State);
            Assert.Null(ready.ReleasedAt);
        }

        using var downloaded = await scenario.Admin.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, downloaded.StatusCode);
        Assert.Equal(scenario.BigBytes, await downloaded.Content.ReadAsByteArrayAsync());
        var completed = (await scenario.Store().GetAsync(scenario.TenantId, session.Id, default))!;
        Assert.Equal(DownloadState.Completed, completed.State);
    }

    private static async Task<(DownloadSession Session, string Url)> PrepareAsync(FileBackupScenario scenario)
    {
        using var prepared = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { paths = new[] { "Muhasebe/Alt/big.bin" } });
        Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
        var json = AgentWorld.ReadJson(prepared);
        var session = (await scenario.Store().GetAsync(scenario.TenantId, json.GetProperty("sessionId").GetGuid(), default))!;
        return (session, json.GetProperty("downloadUrl").GetString()!);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ObserveIndex(BackupArchiveIndexCache cache, DownloadSession session)
    {
        Assert.True(cache.TryGet(BackupArchiveAccess.CacheKey(session.TenantId, session.ArtifactId, session.Checksum), out var index));
        return new WeakReference(index);
    }

    private static async Task TransferAsync(FileBackupScenario scenario, DownloadSession session, Stream body)
    {
        var http = new DefaultHttpContext();
        http.Response.Body = body;
        using var scope = scenario.World.Factory.Services.CreateScope();
        await scope.ServiceProvider.ForTenant(session.TenantId).GetRequiredService<DownloadStreamer>().StreamAsync(http, session);
        Assert.Equal(StatusCodes.Status200OK, http.Response.StatusCode);
    }

    private sealed class BlockingResponse : MemoryStream
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Started => _started.Task;
        public void Release() => _released.TrySetResult();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _started.TrySetResult();
            await _released.Task.WaitAsync(cancellationToken);
            await base.WriteAsync(buffer, cancellationToken);
        }
    }
}
