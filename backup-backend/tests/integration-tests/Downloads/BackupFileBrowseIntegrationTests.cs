using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using BackupPlatform.Domain.Downloads;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.IntegrationTests;

public sealed class BackupFileBrowseIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 128)]
    [InlineData(true, 65536)]
    public async Task ListsFoldersAndDownloadsASingleFileMatchingSourceSha256(bool encrypted, int chunkSize)
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, encrypted, chunkSize);
        var admin = scenario.Admin;
        using var root = await admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/files/list",
            new { path = "", page = 1, pageSize = 100 });
        Assert.Equal(HttpStatusCode.OK, root.StatusCode);
        var listed = AgentWorld.ReadJson(root);
        Assert.Equal(["Muhasebe", "empty.txt", "root.txt"], listed.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()));
        Assert.True(listed.GetProperty("items")[0].GetProperty("isFolder").GetBoolean());
        Assert.Equal(70027, listed.GetProperty("items")[0].GetProperty("sizeBytes").GetInt64());

        using var search = await admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/files/list",
            new { path = "Muhasebe", search = "rap", page = 1, pageSize = 100 });
        Assert.Equal(HttpStatusCode.OK, search.StatusCode);
        var results = AgentWorld.ReadJson(search);
        Assert.Equal(2, results.GetProperty("items").GetArrayLength());

        using var singlePrepared = await admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { paths = new[] { "Muhasebe/rapor.txt" } });
        Assert.Equal(HttpStatusCode.OK, singlePrepared.StatusCode);
        var single = AgentWorld.ReadJson(singlePrepared);
        Assert.Equal(encrypted, single.GetProperty("decrypted").GetBoolean());
        Assert.Equal(17, single.GetProperty("sizeBytes").GetInt64());
        Assert.Equal(1, single.GetProperty("fileCount").GetInt32());
        Assert.Equal("rapor.txt", single.GetProperty("filename").GetString());
        using var singleContent = await admin.GetAsync(single.GetProperty("downloadUrl").GetString()!);
        Assert.Equal(HttpStatusCode.OK, singleContent.StatusCode);
        Assert.Equal(17, singleContent.Content.Headers.ContentLength);
        Assert.Equal("rapor.txt", singleContent.Content.Headers.ContentDisposition!.FileNameStar);
        Assert.Equal(SHA256.HashData(scenario.RaporBytes), SHA256.HashData(await singleContent.Content.ReadAsByteArrayAsync()));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 128)]
    [InlineData(true, 65536)]
    public async Task SelectionZipEntriesMatchSourceSha256(bool encrypted, int chunkSize)
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, encrypted, chunkSize);
        var admin = scenario.Admin;

        using var zipPrepared = await admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { paths = new[] { "Muhasebe", "root.txt" } });
        Assert.Equal(HttpStatusCode.OK, zipPrepared.StatusCode);
        var zip = AgentWorld.ReadJson(zipPrepared);
        Assert.Equal(70044, zip.GetProperty("sizeBytes").GetInt64());
        Assert.Equal(4, zip.GetProperty("fileCount").GetInt32());
        Assert.StartsWith("Download central backup ", zip.GetProperty("filename").GetString());
        Assert.EndsWith(".zip", zip.GetProperty("filename").GetString());
        using var zipContent = await admin.GetAsync(zip.GetProperty("downloadUrl").GetString()!);
        Assert.Equal(HttpStatusCode.OK, zipContent.StatusCode);
        var zipBytes = await zipContent.Content.ReadAsByteArrayAsync();
        using var archive = new ZipArchive(new MemoryStream(zipBytes));
        Assert.Equal(["Muhasebe/", "Muhasebe/Alt/", "Muhasebe/Alt/big.bin", "Muhasebe/rapor-ozel.txt", "Muhasebe/rapor.txt", "root.txt"],
            archive.Entries.Select(entry => entry.FullName));
        var bigEntry = archive.GetEntry("Muhasebe/Alt/big.bin")!;
        Assert.True(Math.Abs((bigEntry.LastWriteTime.UtcDateTime - DateTime.UtcNow).TotalMinutes) < 5,
            $"Zip entry timestamp was {bigEntry.LastWriteTime:O}, UtcNow={DateTime.UtcNow:O}, Now={DateTime.Now:O}");
        foreach (var (path, source) in new (string, byte[])[]
        {
            ("Muhasebe/Alt/big.bin", scenario.BigBytes),
            ("Muhasebe/rapor-ozel.txt", "Ozel rapor"u8.ToArray()),
            ("Muhasebe/rapor.txt", scenario.RaporBytes),
            ("root.txt", scenario.RaporBytes)
        })
        {
            using var member = archive.GetEntry(path)!.Open();
            Assert.Equal(SHA256.HashData(source), await SHA256.HashDataAsync(member));
        }
    }

    [Fact]
    public async Task WholeDecryptedFileBackupMatchesTheSourceArchiveSha256()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 65536);
        using var prepared = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads", new { decrypt = true });
        Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
        using var content = await scenario.Admin.GetAsync(AgentWorld.ReadJson(prepared).GetProperty("downloadUrl").GetString()!);
        Assert.Equal(HttpStatusCode.OK, content.StatusCode);
        using var downloaded = await content.Content.ReadAsStreamAsync();
        Assert.Equal(SHA256.HashData(scenario.ZipBytes), await SHA256.HashDataAsync(downloaded));
    }

    [Fact]
    public async Task PlatformAdminOtherTenantAndUnverifiedCopiesAreRefused()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128);
        using var denied = await scenario.PlatformAdmin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/files/list",
            new { path = "" });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        using var otherTenant = await scenario.OtherTenantAdmin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/files/list",
            new { path = "" });
        Assert.Equal(HttpStatusCode.Forbidden, otherTenant.StatusCode);
        using var otherPrepare = await scenario.OtherTenantAdmin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { paths = new[] { "root.txt" } });
        Assert.Equal(HttpStatusCode.Forbidden, otherPrepare.StatusCode);

        await scenario.SetReplicaUnavailableAsync(deletePending: true);
        using var pending = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/files/list", new { path = "" });
        Assert.Equal(HttpStatusCode.Conflict, pending.StatusCode);
        Assert.Equal("replica_unavailable", AgentWorld.ReadJson(pending).GetProperty("error").GetString());

        await scenario.SetReplicaUnavailableAsync(deletePending: false);
        using var unverified = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { paths = new[] { "root.txt" } });
        Assert.Equal(HttpStatusCode.Conflict, unverified.StatusCode);
        Assert.Equal("replica_unavailable", AgentWorld.ReadJson(unverified).GetProperty("error").GetString());
    }

    [Fact]
    public async Task WrongSha256BreaksOffTheSingleFileAndNeverWritesAZipCentralDirectory()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128);
        var corrupted = CorruptChecksum(scenario.ZipBytes, Convert.ToHexStringLower(SHA256.HashData(scenario.RaporBytes)));
        Assert.NotEqual(scenario.ZipBytes, corrupted);
        await scenario.ReinstallAsync(corrupted);

        using var prepared = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { paths = new[] { "Muhasebe/rapor.txt" } });
        Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
        var session = AgentWorld.ReadJson(prepared);
        try
        {
            using var content = await scenario.Admin.GetAsync(session.GetProperty("downloadUrl").GetString()!);
            Assert.Equal(HttpStatusCode.Conflict, content.StatusCode);
            Assert.Equal("integrity_mismatch", AgentWorld.ReadJson(content).GetProperty("error").GetString());
        }
        catch (HttpRequestException) { }
        var stored = (await scenario.Store().GetAsync(scenario.TenantId, session.GetProperty("sessionId").GetGuid(), default))!;
        Assert.Equal(DownloadState.Failed, stored.State);
        Assert.Equal("integrity_mismatch", stored.FailureCode);
    }

    [Fact]
    public async Task ConcurrentDownloadsAndClientAbortAreIsolated()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128, kestrel: true);
        var prepare1 = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { paths = new[] { "Muhasebe/Alt/big.bin" } });
        var prepare2 = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { paths = new[] { "Muhasebe/rapor.txt" } });
        Assert.Equal(HttpStatusCode.OK, prepare1.StatusCode);
        Assert.Equal(HttpStatusCode.OK, prepare2.StatusCode);
        var first = AgentWorld.ReadJson(prepare1);
        var second = AgentWorld.ReadJson(prepare2);
        var tasks = await Task.WhenAll(
            scenario.Admin.GetAsync(first.GetProperty("downloadUrl").GetString()!),
            scenario.Admin.GetAsync(second.GetProperty("downloadUrl").GetString()!));
        Assert.Equal(scenario.BigBytes, await tasks[0].Content.ReadAsByteArrayAsync());
        Assert.Equal(scenario.RaporBytes, await tasks[1].Content.ReadAsByteArrayAsync());

        using var abortPrepare = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { paths = new[] { "Muhasebe" } });
        var abort = AgentWorld.ReadJson(abortPrepare);
        using var cts = new CancellationTokenSource();
        using var abortRequest = new HttpRequestMessage(HttpMethod.Get, abort.GetProperty("downloadUrl").GetString()!);
        using var response = await scenario.Admin.Client.SendAsync(abortRequest, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        cts.Cancel();
        var sessionId = abort.GetProperty("sessionId").GetGuid();
        DownloadSession? session = null;
        for (var attempt = 0; attempt < 20; attempt++)
        {
            session = (await scenario.Store().GetAsync(scenario.TenantId, sessionId, default))!;
            if (session.IsTerminal) break;
            await Task.Delay(100);
        }
        Assert.True(session!.IsTerminal, $"State={session?.State}, LeaseOwner={session?.LeaseOwner}");
    }

    [Fact]
    public async Task SelectedPathsGoOnlyToAuditAndNeverToLogs()
    {
        var sink = new NameLogSink();
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128,
            services => services.AddLogging(builder => builder.AddProvider(sink)));
        using var special = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/files/list",
            new { path = "Muhasebe", search = "rapor-ozel" });
        Assert.Equal(HttpStatusCode.OK, special.StatusCode);
        using var prepared = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { paths = new[] { "Muhasebe/rapor-ozel.txt" } });
        Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
        var preparedSession = AgentWorld.ReadJson(prepared);
        var sessionId = preparedSession.GetProperty("sessionId").GetGuid();
        using var content = await scenario.Admin.GetAsync(preparedSession.GetProperty("downloadUrl").GetString()!);
        Assert.Equal(HttpStatusCode.OK, content.StatusCode);
        Assert.Equal("Ozel rapor", await content.Content.ReadAsStringAsync());
        Assert.DoesNotContain(sink.Messages, message => message.Contains("rapor-ozel", StringComparison.OrdinalIgnoreCase));

        await using var context = fixture.CreatePlatformContext();
        var audit = await context.AuditEvents
            .Where(item => item.TenantId == scenario.TenantId && item.Action == "download.requested")
            .OrderByDescending(item => item.At).FirstAsync();
        Assert.DoesNotContain("Muhasebe/rapor-ozel.txt", audit.DetailsJson);
        Assert.Contains("selectedPathsSha256", audit.DetailsJson);
        Assert.True(audit.DetailsJson.Contains("\"selectedFileCount\": 1"), audit.DetailsJson);
        var storedSession = (await scenario.Store().GetAsync(scenario.TenantId, sessionId, default))!;
        Assert.Contains("Muhasebe/rapor-ozel.txt", storedSession.SelectedPathsJson);
        Assert.NotNull(storedSession.SelectedPathsSalt);
    }
    [Fact]
    public async Task MissingSelectionRegistryEntryFailsClosedInsteadOfSendingWholeBackup()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128);
        using var prepared = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.ArtifactPath + "/downloads",
            new { paths = new[] { "Muhasebe/rapor.txt" } });
        Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
        var session = AgentWorld.ReadJson(prepared);
        var sessionId = session.GetProperty("sessionId").GetGuid();
        using var scope = scenario.World.Factory.Services.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<BackupPlatform.Api.Downloads.BackupSelectionRegistry>();
        registry.Remove(sessionId);
        using var content = await scenario.Admin.GetAsync(session.GetProperty("downloadUrl").GetString()!);
        Assert.Equal(HttpStatusCode.Conflict, content.StatusCode);
        Assert.Equal("selection_unavailable", AgentWorld.ReadJson(content).GetProperty("error").GetString());
        var stored = (await scenario.Store().GetAsync(scenario.TenantId, sessionId, default))!;
        Assert.Equal(DownloadState.Failed, stored.State);
        Assert.Equal("selection_unavailable", stored.FailureCode);
    }
    private static byte[] CorruptChecksum(byte[] zipBytes, string hex)
    {
        using var input = new ZipArchive(new MemoryStream(zipBytes));
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in input.Entries)
            {
                var created = archive.CreateEntry(entry.FullName);
                using var source = entry.Open();
                using var target = created.Open();
                if (entry.FullName != "manifest.json")
                {
                    source.CopyTo(target);
                    continue;
                }
                using var reader = new StreamReader(source, Encoding.UTF8, leaveOpen: true);
                var text = reader.ReadToEnd().Replace(hex, new string('0', 64));
                target.Write(Encoding.UTF8.GetBytes(text));
            }
        }
        return output.ToArray();
    }
}

internal sealed class NameLogSink : ILoggerProvider
{
    public List<string> Messages { get; } = [];
    public ILogger CreateLogger(string categoryName) => new SinkLogger(Messages);
    public void Dispose() { }

    private sealed class SinkLogger(List<string> messages) : ILogger
    {
        public IDisposable BeginScope<TState>(TState state) where TState : notnull => new Scope();
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            messages.Add(formatter(state, exception));
        private sealed class Scope : IDisposable { public void Dispose() { } }
    }
}
