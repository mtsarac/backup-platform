using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using BackupPlatform.Agents;
using BackupPlatform.Agents.Enrollment;
using BackupPlatform.Api.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.UnitTests.Agents;

public sealed class AgentDistributionChecksumTests : IAsyncLifetime
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bp-dist-sums-" + Guid.NewGuid().ToString("N"));
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_directory);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AgentDistribution:PackagesDirectory"] = _directory,
            ["AgentDistribution:PublicBaseUrl"] = "https://backup.example/platform/"
        });
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(new AgentSecurityOptions());
        builder.Services.AddSingleton<IPlatformAgentSettingsStore>(new EmptySettingsStore());
        builder.Services.AddSingleton<PlatformAgentSettingsService>();
        _app = builder.Build();
        _app.MapAgentDistributionEndpoints();
        await _app.StartAsync();
        var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        _client = new HttpClient { BaseAddress = new Uri(address) };
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        Directory.Delete(_directory, recursive: true);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private async Task<Dictionary<string, string>> ChecksumsAsync()
    {
        using var response = await _client.GetAsync("/api/agent-dist/SHA256SUMS.txt");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        var text = await response.Content.ReadAsStringAsync();
        Assert.EndsWith("\n", text, StringComparison.Ordinal);
        return text.TrimEnd('\n').Split('\n').ToDictionary(line => line[66..], line => line[..64]);
    }

    [Fact]
    public async Task Checksums_cover_the_served_installers_and_only_the_available_packages()
    {
        await File.WriteAllBytesAsync(Path.Combine(_directory, "backup-agent-linux-x64.tar.gz"), [1, 2, 3]);
        await File.WriteAllBytesAsync(Path.Combine(_directory, "backup-agent-win-x64.zip"), [9, 8, 7, 6]);

        var sums = await ChecksumsAsync();

        Assert.Equal(["backup-agent-linux-x64.tar.gz", "backup-agent-win-x64.zip", "install-agent.sh", "install.ps1"], sums.Keys.Order().ToArray());
        Assert.Equal(Hash([1, 2, 3]), sums["backup-agent-linux-x64.tar.gz"]);
        Assert.Equal(Hash([9, 8, 7, 6]), sums["backup-agent-win-x64.zip"]);
        foreach (var script in new[] { "install.ps1", "install-agent.sh" })
            Assert.Equal(Hash(await _client.GetByteArrayAsync($"/api/agent-dist/{script}")), sums[script]);
    }

    [Fact]
    public async Task Checksums_match_the_bytes_each_package_route_serves_and_follow_a_replaced_file()
    {
        var path = Path.Combine(_directory, "backup-agent-linux-arm64.tar.gz");
        await File.WriteAllBytesAsync(path, [1, 1, 1]);
        Assert.Equal(Hash(await _client.GetByteArrayAsync("/api/agent-dist/packages/linux-arm64")), (await ChecksumsAsync())["backup-agent-linux-arm64.tar.gz"]);

        await File.WriteAllBytesAsync(path, [2, 2, 2, 2]);
        var sums = await ChecksumsAsync();

        Assert.Equal(Hash([2, 2, 2, 2]), sums["backup-agent-linux-arm64.tar.gz"]);
        Assert.Equal(Hash(await _client.GetByteArrayAsync("/api/agent-dist/packages/linux-arm64")), sums["backup-agent-linux-arm64.tar.gz"]);
    }

    [Fact]
    public async Task Setup_wizard_checksum_covers_the_server_address_stamped_into_the_download()
    {
        await File.WriteAllBytesAsync(Path.Combine(_directory, "backup-agent-win-x64-setup.exe"), [4, 5, 6]);

        var sums = await ChecksumsAsync();

        Assert.Equal(Hash(await _client.GetByteArrayAsync("/api/agent-dist/packages/win-x64-setup")), sums["backup-agent-win-x64-setup.exe"]);
    }

    [Fact]
    public async Task Head_request_returns_headers_without_a_body()
    {
        using var head = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/api/agent-dist/SHA256SUMS.txt"));
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData("--server https://backup.example --token 11111111111111111111111111111111.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA --sha256 abc", "must be 64 hexadecimal characters")]
    [InlineData("--sha256", "Missing option value")]
    public async Task Linux_installer_rejects_a_malformed_hash_pin_before_any_change(string arguments, string expectedError)
    {
        if (!OperatingSystem.IsLinux()) return;
        var script = await _client.GetStringAsync("/api/agent-dist/install-agent.sh");
        var start = new ProcessStartInfo("bash", "-s -- " + arguments)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try { await process.StandardInput.WriteAsync(script); }
        catch (IOException) { }
        try { process.StandardInput.Close(); }
        catch (IOException) { }
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try { await process.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
        Assert.NotEqual(0, process.ExitCode);
        Assert.Contains(expectedError, await error);
        Assert.Empty(await output);
    }

    private sealed class EmptySettingsStore : IPlatformAgentSettingsStore
    {
        public Task<PlatformAgentSettingsState?> GetAsync(CancellationToken cancellationToken) => Task.FromResult<PlatformAgentSettingsState?>(null);
        public Task SaveAsync(string? serverUrl, int enrollmentTokenLifetimeMinutes, BackupPlatform.Domain.Identity.UserId actor, DateTimeOffset now, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task RecordUpdatePublishedAsync(BackupPlatform.Domain.Identity.UserId actor, string platform, string version, string packageSha256, long packageSize, string keyId, DateTimeOffset now, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task RecordUpdateRetirementAsync(BackupPlatform.Domain.Identity.UserId actor, string platform, string version, bool retired, DateTimeOffset now, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
