using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using BackupPlatform.Api.Observability;
using BackupPlatform.Application.Observability;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BackupPlatform.IntegrationTests;

[CollectionDefinition("MetricsSerial", DisableParallelization = true)]
public sealed class MetricsSerialCollection;

[Collection("MetricsSerial")]
public sealed class MetricsEndpointIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private const string Token = "integration-metrics-token-0123456789";
    private static readonly string[] RefusalReasons =
    [
        "central_upload_refused", "invalid_request", "lease_conflict", "upload_cancelled", "upload_state_conflict",
        CentralUploadErrors.Incomplete, CentralUploadErrors.InsufficientSpace, CentralUploadErrors.IntegrityMismatch,
        CentralUploadErrors.OffsetMismatch, CentralUploadErrors.QuotaExceeded, CentralUploadErrors.ScopeNotConfigured, CentralUploadErrors.Unavailable,
        CentralUploadErrors.UploadInProgress, BackupPlatform.Application.Storage.WorkspaceFenceRefusal.StorageMoving
    ];

    private static readonly Dictionary<string, string[]> AllowedLabels = new(StringComparer.Ordinal)
    {
        ["agent_heartbeat_age_max_seconds"] = ["otel_scope_name", "otel_scope_version"],
        ["agent_heartbeat_age_seconds"] = ["otel_scope_name", "otel_scope_version", "le"],
        ["aspnetcore_authentication_authenticate_duration_seconds_bucket"] = ["otel_scope_name", "aspnetcore_authentication_result", "aspnetcore_authentication_scheme", "le"],
        ["aspnetcore_authentication_authenticate_duration_seconds_count"] = ["otel_scope_name", "aspnetcore_authentication_result", "aspnetcore_authentication_scheme"],
        ["aspnetcore_authentication_authenticate_duration_seconds_sum"] = ["otel_scope_name", "aspnetcore_authentication_result", "aspnetcore_authentication_scheme"],
        ["aspnetcore_authentication_challenges_total"] = ["otel_scope_name", "aspnetcore_authentication_scheme"],
        ["aspnetcore_authentication_sign_ins_total"] = ["otel_scope_name", "aspnetcore_authentication_scheme"],
        ["aspnetcore_authorization_attempts_total"] = ["otel_scope_name", "aspnetcore_authorization_result", "aspnetcore_user_is_authenticated"],
        ["aspnetcore_rate_limiting_active_request_leases"] = ["otel_scope_name", "aspnetcore_rate_limiting_policy"],
        ["aspnetcore_rate_limiting_request_lease_duration_seconds_bucket"] = ["otel_scope_name", "aspnetcore_rate_limiting_policy", "le"],
        ["aspnetcore_rate_limiting_request_lease_duration_seconds_count"] = ["otel_scope_name", "aspnetcore_rate_limiting_policy"],
        ["aspnetcore_rate_limiting_request_lease_duration_seconds_sum"] = ["otel_scope_name", "aspnetcore_rate_limiting_policy"],
        ["aspnetcore_rate_limiting_requests_total"] = ["otel_scope_name", "aspnetcore_rate_limiting_policy", "aspnetcore_rate_limiting_result"],
        ["aspnetcore_routing_match_attempts_total"] = ["otel_scope_name", "aspnetcore_routing_is_fallback", "aspnetcore_routing_match_status", "http_route"],
        ["backup_runs_total"] = ["otel_scope_name", "otel_scope_version", "outcome"],
        ["central_upload_refusals_total"] = ["otel_scope_name", "otel_scope_version", "reason"],
        ["dotnet_assembly_count"] = ["otel_scope_name"],
        ["dotnet_exceptions_total"] = ["otel_scope_name", "error_type"],
        ["dotnet_gc_collections_total"] = ["otel_scope_name", "gc_heap_generation"],
        ["dotnet_gc_heap_total_allocated_bytes_total"] = ["otel_scope_name"],
        ["dotnet_gc_last_collection_heap_fragmentation_size_bytes"] = ["otel_scope_name", "gc_heap_generation"],
        ["dotnet_gc_last_collection_heap_size_bytes"] = ["otel_scope_name", "gc_heap_generation"],
        ["dotnet_gc_last_collection_memory_committed_size_bytes"] = ["otel_scope_name"],
        ["dotnet_gc_pause_time_seconds_total"] = ["otel_scope_name"],
        ["dotnet_jit_compilation_time_seconds_total"] = ["otel_scope_name"],
        ["dotnet_jit_compiled_il_size_bytes_total"] = ["otel_scope_name"],
        ["dotnet_jit_compiled_methods_total"] = ["otel_scope_name"],
        ["dotnet_monitor_lock_contentions_total"] = ["otel_scope_name"],
        ["dotnet_process_cpu_count"] = ["otel_scope_name"],
        ["dotnet_process_cpu_time_seconds_total"] = ["otel_scope_name", "cpu_mode"],
        ["dotnet_process_memory_working_set_bytes"] = ["otel_scope_name"],
        ["dotnet_thread_pool_queue_length"] = ["otel_scope_name"],
        ["dotnet_thread_pool_thread_count"] = ["otel_scope_name"],
        ["dotnet_thread_pool_work_item_count_total"] = ["otel_scope_name"],
        ["dotnet_timer_count"] = ["otel_scope_name"],
        ["http_client_active_requests"] = ["otel_scope_name", "http_request_method", "url_scheme"],
        ["http_client_connection_duration_seconds_bucket"] = ["otel_scope_name", "url_scheme", "le"],
        ["http_client_connection_duration_seconds_count"] = ["otel_scope_name", "url_scheme"],
        ["http_client_connection_duration_seconds_sum"] = ["otel_scope_name", "url_scheme"],
        ["http_client_open_connections"] = ["otel_scope_name", "url_scheme"],
        ["http_client_request_duration_seconds_bucket"] = ["otel_scope_name", "http_request_method", "http_response_status_code", "url_scheme", "le"],
        ["http_client_request_duration_seconds_count"] = ["otel_scope_name", "http_request_method", "http_response_status_code", "url_scheme"],
        ["http_client_request_duration_seconds_sum"] = ["otel_scope_name", "http_request_method", "http_response_status_code", "url_scheme"],
        ["http_client_request_time_in_queue_seconds_bucket"] = ["otel_scope_name", "http_request_method", "url_scheme", "le"],
        ["http_client_request_time_in_queue_seconds_count"] = ["otel_scope_name", "http_request_method", "url_scheme"],
        ["http_client_request_time_in_queue_seconds_sum"] = ["otel_scope_name", "http_request_method", "url_scheme"],
        ["http_server_active_requests"] = ["otel_scope_name", "http_request_method"],
        ["http_server_request_duration_seconds_bucket"] = ["otel_scope_name", "http_request_method", "http_response_status_code", "http_route", "le"],
        ["http_server_request_duration_seconds_count"] = ["otel_scope_name", "http_request_method", "http_response_status_code", "http_route"],
        ["http_server_request_duration_seconds_sum"] = ["otel_scope_name", "http_request_method", "http_response_status_code", "http_route"],
        ["target_info"] = ["telemetry_sdk_name", "telemetry_sdk_language", "telemetry_sdk_version", "service_name"]
    };

    private static Dictionary<string, string?> Enabled(string? listener = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Metrics:Enabled"] = "true",
            ["Metrics:Token"] = Token
        };
        if (listener is not null) settings["Metrics:Listener"] = listener;
        return settings;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task RespondOnceAsync(TcpListener listener)
    {
        using var client = await listener.AcceptTcpClientAsync();
        var stream = client.GetStream();
        using var reader = new System.IO.StreamReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        var requestLine = await reader.ReadLineAsync();
        while (await reader.ReadLineAsync() is { Length: > 0 }) { }
        var status = requestLine is not null && requestLine.StartsWith("POST ", StringComparison.Ordinal) ? "404 Not Found" : "200 OK";
        await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string path, string? token = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static async Task<string> ScrapeAsync(HttpClient client, string? token = null)
    {
        using var response = await GetAsync(client, "/metrics", token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static int SeriesCount(string document) => document.Split('\n')
        .Count(line => line.Length != 0 && !line.StartsWith('#')
            && !line.StartsWith("dotnet_exceptions_total", StringComparison.Ordinal)
            && IsCountedHttpClientSeries(line));

    private static bool IsCountedHttpClientSeries(string line)
    {
        if (!line.StartsWith("http_client_", StringComparison.Ordinal)) return true;
        if (!line.Contains("url_scheme=\"http\"", StringComparison.Ordinal)) return false;
        if (line.Contains("http_request_method=\"", StringComparison.Ordinal)
            && !line.Contains("http_request_method=\"GET\"", StringComparison.Ordinal)) return false;
        return !line.Contains("http_response_status_code=\"", StringComparison.Ordinal)
            || line.Contains("http_response_status_code=\"200\"", StringComparison.Ordinal);
    }

    private static string[] TagKeys(string line)
    {
        var start = line.IndexOf('{');
        var end = line.IndexOf('}');
        if (start < 0 || end < start) return [];
        return line[(start + 1)..end].Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=')[0]).ToArray();
    }

    private static double Bucket(string document, string le) => double.Parse(document.Split('\n')
        .Single(line => line.StartsWith("agent_heartbeat_age_seconds{", StringComparison.Ordinal) && line.Contains($"le=\"{le}\"", StringComparison.Ordinal))
        .Split(' ')[^1], System.Globalization.CultureInfo.InvariantCulture);

    private static double Maximum(string document) => double.Parse(document.Split('\n')
        .Single(line => line.StartsWith("agent_heartbeat_age_max_seconds{", StringComparison.Ordinal))
        .Split(' ')[^1], System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task Metrics_are_not_found_when_disabled()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        using var response = await GetAsync(world.Anonymous, "/metrics");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Metrics_require_the_bearer_token_on_the_ordinary_listener()
    {
        await using var world = await AgentWorld.CreateAsync(fixture, configuration: Enabled());
        using (var missing = await GetAsync(world.Anonymous, "/metrics"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
            Assert.Equal("Bearer", missing.Headers.WwwAuthenticate.ToString());
        }
        using (var invalid = await GetAsync(world.Anonymous, "/metrics", "not-the-token"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
        }
        using (var live = await world.Anonymous.GetAsync("/health/live"))
        {
            Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        }
        using var response = await GetAsync(world.Anonymous, "/metrics", Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("text/plain", response.Content.Headers.ContentType?.MediaType);
        var document = await response.Content.ReadAsStringAsync();
        Assert.Contains("http_server_request_duration_seconds", document);
        Assert.Contains("dotnet_", document);
    }

    [Fact]
    public async Task The_document_carries_no_tenant_agent_host_area_or_arbitrary_path_label()
    {
        await using var world = await AgentWorld.CreateAsync(fixture, configuration: Enabled());
        var setup = await world.CreateTenantAsync();
        var agent = await world.EnrollAsync(setup);
        var areaName = $"Area {Guid.NewGuid():N}";
        await using (var context = fixture.CreatePlatformContext())
        {
            context.StorageAreas.Add(new StorageArea(Guid.NewGuid(), areaName, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")),
                "volume-" + Guid.NewGuid().ToString("N"), null, true, false, null, DateTimeOffset.UtcNow));
            await context.SaveChangesAsync();
        }
        var arbitraryPath = $"/api/not-a-route-{Guid.NewGuid():N}";
        using (var miss = await setup.Admin.GetAsync(arbitraryPath))
        {
            Assert.Equal(HttpStatusCode.NotFound, miss.StatusCode);
        }
        using (var heartbeat = await world.HeartbeatAsync(agent))
        {
            Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);
        }
        var document = await ScrapeAsync(world.Anonymous, Token);
        Assert.DoesNotContain(setup.Tenant.Name, document, StringComparison.Ordinal);
        Assert.DoesNotContain(agent.AgentId.ToString("D"), document, StringComparison.Ordinal);
        Assert.DoesNotContain("integration-host", document, StringComparison.Ordinal);
        Assert.DoesNotContain(areaName, document, StringComparison.Ordinal);
        Assert.DoesNotContain(arbitraryPath, document, StringComparison.Ordinal);
        Assert.DoesNotContain("tenant_id", document, StringComparison.Ordinal);
        Assert.DoesNotContain("agent_id", document, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Heartbeat_age_is_aggregated_and_never_per_agent()
    {
        var clock = new MutableClock(new DateTimeOffset(2031, 5, 6, 7, 8, 9, TimeSpan.Zero));
        await using var world = await AgentWorld.CreateAsync(fixture, clock: clock, configuration: Enabled());
        var setup = await world.CreateTenantAsync();
        var agents = new[]
        {
            await world.EnrollAsync(setup),
            await world.EnrollAsync(setup),
            await world.EnrollAsync(setup)
        };
        foreach (var agent in agents)
        {
            using var response = await world.HeartbeatAsync(agent);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            clock.Advance(TimeSpan.FromMinutes(5));
        }
        var document = await ScrapeAsync(world.Anonymous, Token);
        var withinMinute = Bucket(document, "60");
        var withinFiveMinutes = Bucket(document, "300");
        var withinFifteenMinutes = Bucket(document, "900");
        var withinHour = Bucket(document, "3600");
        var all = Bucket(document, "+Inf");
        Assert.True(withinMinute <= withinFiveMinutes && withinFiveMinutes <= withinFifteenMinutes
            && withinFifteenMinutes <= withinHour && withinHour <= all, document);
        Assert.True(withinFiveMinutes >= 1, document);
        Assert.True(withinFifteenMinutes >= 3, document);
        Assert.True(all >= 3, document);
        Assert.True(Maximum(document) >= 900, document);
        Assert.DoesNotContain(agents[0].AgentId.ToString("D"), document, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_isolated_listener_serves_only_metrics_without_a_token()
    {
        var port = FreePort();
        await using var world = await AgentWorld.CreateAsync(fixture, kestrel: true,
            configuration: Enabled($"http://127.0.0.1:{port}"));
        using var metrics = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        using (var traffic = await world.Anonymous.GetAsync("/health/live"))
        {
            Assert.Equal(HttpStatusCode.OK, traffic.StatusCode);
        }
        using (var scrape = await metrics.GetAsync("/metrics"))
        {
            Assert.Equal(HttpStatusCode.OK, scrape.StatusCode);
            var document = await scrape.Content.ReadAsStringAsync();
            Assert.Contains("dotnet_", document);
            var serverLines = document.Split('\n').Where(line => line.StartsWith("http_server", StringComparison.Ordinal)).ToList();
            Assert.NotEmpty(serverLines);
            string[] allowed = ["http_request_method", "http_route", "http_response_status_code", "otel_scope_name", "otel_scope_version", "le"];
            Assert.All(serverLines, line => Assert.All(TagKeys(line), key => Assert.Contains(key, allowed)));
        }
        using (var other = await metrics.GetAsync("/health/live"))
        {
            Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        }
        using (var ordinary = await GetAsync(world.Anonymous, "/metrics"))
        {
            Assert.Equal(HttpStatusCode.NotFound, ordinary.StatusCode);
        }
    }

    [Fact]
    public async Task The_documented_series_bound_holds_under_a_populated_fixture()
    {
        await using var world = await AgentWorld.CreateAsync(fixture, configuration: Enabled());
        var setup = await world.CreateTenantAsync();
        var agent = await world.EnrollAsync(setup);
        await using (var context = fixture.CreatePlatformContext())
        {
            for (var index = 0; index < 4; index++)
            {
                context.StorageAreas.Add(new StorageArea(Guid.NewGuid(), $"Area {index} {Guid.NewGuid():N}",
                    Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), "volume-" + Guid.NewGuid().ToString("N"), null, true, false, null,
                    DateTimeOffset.UtcNow));
            }
            await context.SaveChangesAsync();
        }
        using (var heartbeat = await world.HeartbeatAsync(agent))
        {
            Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);
        }
        foreach (var path in new[] { "/health/live", "/health/ready", "/api/not-a-route" })
        {
            using var response = await world.Anonymous.GetAsync(path);
        }
        var metrics = world.Factory.Services.GetRequiredService<PlatformMetrics>();
        foreach (var status in new[] { BackupStatus.Succeeded, BackupStatus.Failed, BackupStatus.Cancelled, BackupStatus.AgentLost })
            metrics.RecordBackupRun(status);
        foreach (var reason in RefusalReasons) metrics.RecordCentralUploadRefusal(reason);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var address = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
            using (var probe = new HttpClient())
            {
                var servingGet = RespondOnceAsync(listener);
                using (var response = await probe.GetAsync(address))
                {
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                }
                await servingGet;
                var servingPost = RespondOnceAsync(listener);
                using (var response = await probe.PostAsync(address, new ByteArrayContent([])))
                {
                    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                }
                await servingPost;
            }
        }
        finally
        {
            listener.Stop();
        }
        var document = await ScrapeAsync(world.Anonymous, Token);
        AssertLabels(document);
        Assert.Contains(document.Split('\n'), line => line.StartsWith("http_client_request_duration_seconds_bucket", StringComparison.Ordinal)
            && line.Contains("http_request_method=\"POST\"", StringComparison.Ordinal)
            && line.Contains("http_response_status_code=\"404\"", StringComparison.Ordinal));
        var series = SeriesCount(document);
        Assert.True(series <= MetricsSeriesBound.FixedSeries,
            $"{series} series exceeds the documented bound {MetricsSeriesBound.FixedSeries} (hosts/api/Observability/METRICS.md).");
    }

    private static void AssertLabels(string document)
    {
        foreach (var line in document.Split('\n').Where(line => line.Length != 0 && !line.StartsWith('#')))
        {
            var name = line.Split('{', ' ')[0];
            Assert.True(AllowedLabels.TryGetValue(name, out var allowed), $"Undocumented metric {name}.");
            Assert.All(TagKeys(line), key => Assert.Contains(key, allowed!));
        }
    }
}
