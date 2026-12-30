using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Storage;
using BackupPlatform.IntegrationTests.Storage.Connections;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.Storage;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Ftp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class FtpStorageEndpointIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static Dictionary<string, string?> Settings() => new()
    {
        ["Backups:Ftp:AllowedPrivateNetworks:0"] = "10.0.0.0/8",
        ["Backups:Ftp:AllowedPrivateNetworks:1"] = "172.16.0.0/12",
        ["Backups:Ftp:AllowedPrivateNetworks:2"] = "192.168.0.0/16",
        ["Backups:Ftp:AllowedPrivateNetworks:3"] = "127.0.0.0/8"
    };

    private static Dictionary<string, string> Configuration(FtpServer server, string encryption, string? folder = null, string? fingerprint = null)
    {
        var configuration = new Dictionary<string, string>
        {
            ["host"] = server.Host, ["port"] = "21", ["username"] = server.User, ["encryption"] = encryption
        };
        if (folder is not null) configuration["folder"] = folder;
        if (fingerprint is not null) configuration["certificateFingerprint"] = fingerprint;
        return configuration;
    }

    private static async Task<(Guid Id, string Body)> CreateAsync(StorageConnectionApiIntegrationTests.ApiWorld world, FtpServer server,
        string name, string encryption, string? password = null, string? folder = null, string? fingerprint = null)
    {
        using var created = await world.Admin.SendAsync(HttpMethod.Post, world.TenantRoot + "/storage-connections", new
        {
            providerType = "ftp", name,
            configuration = Configuration(server, encryption, folder, fingerprint),
            secret = new Dictionary<string, string> { ["password"] = password ?? server.Password }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(body);
        return (json.RootElement.GetProperty("id").GetGuid(), body);
    }

    private static async Task<JsonElement> TestAsync(StorageConnectionApiIntegrationTests.ApiWorld world, Guid id)
    {
        using var tested = await world.Admin.SendAsync(HttpMethod.Post, $"{world.TenantRoot}/storage-connections/{id}/test", new { });
        Assert.Equal(HttpStatusCode.OK, tested.StatusCode);
        using var json = JsonDocument.Parse(await tested.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    [Fact]
    public async Task Connection_test_folder_browsing_and_creation_work_against_a_real_ftps_server_without_exposing_the_password()
    {
        var certificate = TestContainers.CreateFtpCertificate();
        await using var server = TestContainers.StartFtp(true, certificate);
        await using var world = await StorageConnectionApiIntegrationTests.ApiWorld.CreateAsync(fixture, configuration: Settings());
        var (id, createdBody) = await CreateAsync(world, server, "FTPS NAS", "ftps", fingerprint: server.Fingerprint);
        Assert.DoesNotContain(server.Password, createdBody, StringComparison.Ordinal);
        using var createdJson = JsonDocument.Parse(createdBody);
        var view = createdJson.RootElement;
        Assert.True(view.GetProperty("hasSecret").GetBoolean());
        Assert.Equal("password", Assert.Single(view.GetProperty("secretFieldNames").EnumerateArray()).GetString());
        Assert.Equal("ftps", view.GetProperty("configuration").GetProperty("encryption").GetString());

        var testedJson = await TestAsync(world, id);
        Assert.Equal("Succeeded", testedJson.GetProperty("test").GetProperty("status").GetString());
        Assert.Equal("ok", testedJson.GetProperty("test").GetProperty("code").GetString());
        Assert.Equal("/backup-platform", testedJson.GetProperty("connection").GetProperty("configuration").GetProperty("folder").GetString());
        Assert.DoesNotContain(server.Password, testedJson.ToString(), StringComparison.Ordinal);

        using var listed = await world.Admin.GetAsync($"{world.TenantRoot}/storage-connections/{id}/folders?folder=/");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        var listedBody = await listed.Content.ReadAsStringAsync();
        Assert.DoesNotContain(server.Password, listedBody, StringComparison.Ordinal);
        using var listing = JsonDocument.Parse(listedBody);
        Assert.Equal("/", listing.RootElement.GetProperty("currentFolder").GetString());
        Assert.Equal("/backup-platform", listing.RootElement.GetProperty("resolvedBaseDirectory").GetString());
        Assert.Contains(listing.RootElement.GetProperty("entries").EnumerateArray(), entry => entry.GetProperty("name").GetString() == "backup-platform");

        using var createdFolder = await world.Admin.SendAsync(HttpMethod.Post, $"{world.TenantRoot}/storage-connections/{id}/folders",
            new { parent = "/backup-platform", name = $"Klasor {Guid.NewGuid():N}" });
        Assert.Equal(HttpStatusCode.OK, createdFolder.StatusCode);
        Assert.DoesNotContain(server.Password, await createdFolder.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        await using var context = fixture.CreatePlatformContext();
        var audits = await context.AuditEvents.AsNoTracking().Where(row => row.TenantId == world.Tenant.Id).ToListAsync();
        Assert.Contains(audits, row => row.Action == StorageConnectionAuditActions.FolderCreated && row.TargetId == id.ToString("D"));
        Assert.DoesNotContain(audits, row => row.DetailsJson.Contains(server.Password, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Connection_tests_report_certificate_protocol_and_folder_failures_with_distinct_codes()
    {
        await using var world = await StorageConnectionApiIntegrationTests.ApiWorld.CreateAsync(fixture, configuration: Settings());
        await using (var plain = TestContainers.StartFtp(false))
        {
            var wrongPassword = await CreateAsync(world, plain, "Wrong password", "none", password: "not-the-password");
            var wrongTest = await TestAsync(world, wrongPassword.Id);
            Assert.Equal(("Failed", "authentication_failed"), (wrongTest.GetProperty("test").GetProperty("status").GetString(), wrongTest.GetProperty("test").GetProperty("code").GetString()));
            Assert.DoesNotContain("not-the-password", wrongTest.ToString(), StringComparison.Ordinal);

            var missingFolder = await CreateAsync(world, plain, "Missing folder", "none", folder: "/missing-folder");
            var missingTest = await TestAsync(world, missingFolder.Id);
            Assert.Equal(("Failed", "storage_folder_not_found"), (missingTest.GetProperty("test").GetProperty("status").GetString(), missingTest.GetProperty("test").GetProperty("code").GetString()));

            var ftpsOnPlain = await CreateAsync(world, plain, "FTPS on plain", "ftps");
            var protocolTest = await TestAsync(world, ftpsOnPlain.Id);
            Assert.Equal(("Failed", "tls_not_offered"), (protocolTest.GetProperty("test").GetProperty("status").GetString(), protocolTest.GetProperty("test").GetProperty("code").GetString()));
        }

        var certificate = TestContainers.CreateFtpCertificate();
        await using (var tls = TestContainers.StartFtp(true, certificate))
        {
            var untrusted = await CreateAsync(world, tls, "Untrusted certificate", "ftps");
            var untrustedTest = await TestAsync(world, untrusted.Id);
            Assert.Equal(("Failed", "certificate_untrusted"), (untrustedTest.GetProperty("test").GetProperty("status").GetString(), untrustedTest.GetProperty("test").GetProperty("code").GetString()));

            var mismatch = await CreateAsync(world, tls, "Mismatched certificate", "ftps", fingerprint: TestContainers.CreateFtpCertificate().Fingerprint);
            var mismatchTest = await TestAsync(world, mismatch.Id);
            Assert.Equal(("Failed", "certificate_mismatch"), (mismatchTest.GetProperty("test").GetProperty("status").GetString(), mismatchTest.GetProperty("test").GetProperty("code").GetString()));
        }

        var reuseCertificate = TestContainers.CreateFtpCertificate();
        await using (var reuse = TestContainers.StartFtp(true, reuseCertificate, requireSessionReuse: true))
        {
            var provider = await CreateAsync(world, reuse, "Session reuse", "ftps", fingerprint: reuse.Fingerprint);
            var reuseTest = await TestAsync(world, provider.Id);
            Assert.Equal(("Failed", "tls_session_reuse_required"), (reuseTest.GetProperty("test").GetProperty("status").GetString(), reuseTest.GetProperty("test").GetProperty("code").GetString()));
        }
    }

    [Fact]
    public async Task Updating_the_certificate_fingerprint_runs_a_live_test_and_refuses_a_changed_certificate()
    {
        var certificate = TestContainers.CreateFtpCertificate();
        await using var server = TestContainers.StartFtp(true, certificate);
        await using var world = await StorageConnectionApiIntegrationTests.ApiWorld.CreateAsync(fixture, configuration: Settings());
        var (id, _) = await CreateAsync(world, server, "FTPS pinned", "ftps", fingerprint: server.Fingerprint);

        var other = TestContainers.CreateFtpCertificate();
        var configuration = Configuration(server, "ftps", fingerprint: other.Fingerprint);
        using var updated = await world.Admin.SendAsync(HttpMethod.Put, $"{world.TenantRoot}/storage-connections/{id}", new { configuration });
        Assert.Equal(HttpStatusCode.Conflict, updated.StatusCode);
        using var updatedJson = JsonDocument.Parse(await updated.Content.ReadAsStringAsync());
        Assert.Equal("certificate_mismatch", updatedJson.RootElement.GetProperty("error").GetString());
        Assert.DoesNotContain(server.Password, updatedJson.RootElement.ToString(), StringComparison.Ordinal);

        using var fetched = await world.Admin.GetAsync($"{world.TenantRoot}/storage-connections/{id}");
        using var fetchedJson = JsonDocument.Parse(await fetched.Content.ReadAsStringAsync());
        Assert.Equal(server.Fingerprint, fetchedJson.RootElement.GetProperty("configuration").GetProperty("certificateFingerprint").GetString());
    }

    [Fact]
    public async Task Private_ftp_address_not_allowed_for_the_backend_tests_not_testable_and_can_be_saved()
    {
        await using var world = await StorageConnectionApiIntegrationTests.ApiWorld.CreateAsync(fixture);
        var configuration = new Dictionary<string, string>
        {
            ["host"] = "192.168.50.10", ["port"] = "21", ["username"] = "backup", ["encryption"] = "ftps"
        };
        using var created = await world.Admin.SendAsync(HttpMethod.Post, world.TenantRoot + "/storage-connections", new
        {
            providerType = "ftp", name = "Private FTPS", configuration,
            secret = new Dictionary<string, string> { ["password"] = "private-secret" }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdBody = await created.Content.ReadAsStringAsync();
        Assert.DoesNotContain("private-secret", createdBody, StringComparison.Ordinal);
        var id = JsonDocument.Parse(createdBody).RootElement.GetProperty("id").GetGuid();

        var tested = await TestAsync(world, id);
        Assert.Equal(("NotTestable", "agent_side_storage"), (tested.GetProperty("test").GetProperty("status").GetString(), tested.GetProperty("test").GetProperty("code").GetString()));
        Assert.DoesNotContain("private-secret", tested.ToString(), StringComparison.Ordinal);

        using var listed = await world.Admin.GetAsync($"{world.TenantRoot}/storage-connections/{id}");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Repair_from_central_storage_to_ftp_writes_and_verifies_the_copy_and_locks_the_location_fields(bool tls)
    {
        var certificate = tls ? TestContainers.CreateFtpCertificate() : null;
        await using var server = TestContainers.StartFtp(tls, certificate);
        await using var world = await StorageConnectionApiIntegrationTests.ApiWorld.CreateAsync(fixture, withCentralStorage: true, configuration: Settings());
        var tenant = world.Tenant.Id;
        var encryption = tls ? "ftps" : "none";
        var (connectionId, _) = await CreateAsync(world, server, "Repair FTP", encryption, fingerprint: tls ? server.Fingerprint : null);
        var harness = new BackupStoreHarness(fixture);
        var agent = new StoreAgent(tenant, await harness.AddAgentToAsync(tenant));
        var central = await BackupStoreHarness.EnsureConnectionAsync(fixture, tenant, "central");
        var configuration = BackupStoreHarness.Configuration() with
        {
            Destinations =
            [
                new BackupDestination("central", central.Id, true),
                new BackupDestination("ftp", connectionId) { Direct = true }
            ]
        };
        var job = new BackupJob(Guid.NewGuid(), tenant, "Repair", agent.AgentId, configuration, BackupStoreHarness.T0, null, BackupOverlapPolicy.Queue);
        job = (await harness.Store().CreateJobAsync(job, default))!;
        var store = harness.Store();
        var run = await harness.StartRunAsync(store, job, Guid.NewGuid().ToString("N"), BackupStoreHarness.T0);
        await harness.SnapshotDestinationsAsync(run.Id, ["central", "ftp"]);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, BackupStoreHarness.T0))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, BackupStoreHarness.T0);
        byte[] content = [1, 2, 3, 4, 5, 6, 7, 8];
        var checksum = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        var key = $"{ManagedBackupLayout.AttemptScope(tenant.Value, job.Id, run.Id, claim.Attempt.Id)}/full.bak";
        var resolver = world.World.Factory.Services.GetRequiredService<IBackupStorageResolver>();
        var centralProvider = resolver.Resolve(tenant, "central", "central")!;
        using (var upload = new MemoryStream(content))
            await centralProvider.PutAsync(new StorageObjectKey(key), upload,
                new StoragePutOptions(StorageOverwritePolicy.Fail, new ContentChecksum(ChecksumAlgorithm.Sha256, checksum), content.Length), null, default);
        var completion = new BackupPlatform.Application.Backups.BackupCompletion("Succeeded", null, new BackupArtifactResult(content.Length, checksum, checksum, "sha256",
            BackupStoreHarness.T0, "{}", "{}", [new BackupReplicaResult("central", "central", key, content.Length, checksum, "sha256", "Verified", "ReadBack",
                BackupStoreHarness.T0, BackupStoreHarness.T0, central.Id)]));
        await BackupStoreHarness.CompleteWithCentralAsync(store, claim, completion, BackupStoreHarness.T0);
        await using (var db = fixture.CreatePlatformContext())
        {
            var artifactId = await db.BackupArtifacts.Where(a => a.TenantId == tenant && a.AttemptId == claim.Attempt.Id).Select(a => a.Id).SingleAsync();
            var repairs = new ReplicaRepairStoreFacade(fixture.Options);
            var service = new ReplicaRepairService(repairs, repairs, resolver, new MutableClock(BackupStoreHarness.T0),
                NullLogger<ReplicaRepairService>.Instance);
            var started = await service.StartRepairAsync(tenant, artifactId, new StartReplicaRepairRequest(StorageConnectionId: connectionId), null, default);
            Assert.True(started.Success, started.Message);
            var claimedRepair = await repairs.ClaimDueRepairAsync("test-worker", BackupStoreHarness.T0, ReplicaRepairService.DefaultLeaseDuration, default, tenant);
            Assert.NotNull(claimedRepair);
            var operation = await service.ExecuteClaimedRepairAsync(claimedRepair!, default);
            Assert.Equal("Succeeded", operation!.Status);
            Assert.NotNull(operation.TargetKey);
            var ftpProvider = resolver.Resolve(tenant, "ftp", connectionId.ToString("D"));
            Assert.NotNull(ftpProvider);
            await using var read = await ftpProvider!.OpenReadAsync(new StorageObjectKey(operation.TargetKey!), default);
            using var copy = new MemoryStream();
            await read.CopyToAsync(copy);
            Assert.Equal(content, copy.ToArray());
        }

        foreach (var change in new[] { ("folder", "/other"), ("host", "203.0.113.9"), ("port", "2121") })
        {
            var locked = Configuration(server, encryption, fingerprint: tls ? server.Fingerprint : null);
            locked[change.Item1] = change.Item2;
            using var update = await world.Admin.SendAsync(HttpMethod.Put, $"{world.TenantRoot}/storage-connections/{connectionId}", new { configuration = locked });
            Assert.Equal(HttpStatusCode.Conflict, update.StatusCode);
            using var updateJson = JsonDocument.Parse(await update.Content.ReadAsStringAsync());
            Assert.Equal("connection_in_use", updateJson.RootElement.GetProperty("error").GetString());
        }
    }
}
