using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace BackupPlatform.IntegrationTests;

public sealed class DownloadPrepareBodyLimitTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task FiveThousandEscapedFourHundredCharacterPathsReachPathValidation()
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128, kestrel: true);
        var segment = new string('界', 197);
        var paths = Enumerable.Range(0, 5_000).Select(i => $"{segment}/{segment}{i:D5}").ToArray();
        using var response = await PostAsync(scenario, JsonSerializer.SerializeToUtf8Bytes(new { paths }), chunked: false);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("path_not_found", AgentWorld.ReadJson(response).GetProperty("error").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OversizedBodyReturnsSelectionTooLarge(bool chunked)
    {
        await using var scenario = await FileBackupScenario.CreateAsync(fixture, true, 128, kestrel: true);
        var body = new byte[12 * 1024 * 1024 + 1];
        var prefix = "{\"paths\":[\""u8;
        var suffix = "\"]}"u8;
        prefix.CopyTo(body);
        body.AsSpan(prefix.Length, body.Length - prefix.Length - suffix.Length).Fill((byte)'a');
        suffix.CopyTo(body.AsSpan(body.Length - suffix.Length));
        using var response = await PostAsync(scenario, body, chunked);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("selection_too_large", AgentWorld.ReadJson(response).GetProperty("error").GetString());
    }

    private static async Task<HttpResponseMessage> PostAsync(FileBackupScenario scenario, byte[] body, bool chunked)
    {
        var client = scenario.Admin.Client;
        using var tokenResponse = await client.GetAsync("/api/auth/antiforgery");
        var token = AgentWorld.ReadJson(tokenResponse).GetProperty("requestToken").GetString()!;
        using var request = new HttpRequestMessage(HttpMethod.Post, scenario.ArtifactPath + "/downloads")
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new ByteArrayContent(body)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add("X-CSRF-TOKEN", token);
        if (chunked) request.Headers.TransferEncodingChunked = true;
        else request.Headers.ExpectContinue = true;
        return await client.SendAsync(request);
    }
}
