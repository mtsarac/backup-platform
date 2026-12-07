using System.Text.Json;

namespace BackupPlatform.UnitTests.OpenApi;

internal static class OpenApiContract
{
    public static void AssertTypedJsonResponse(string path, string method, string status)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(OpenApiPath()));
        var response = document.RootElement.GetProperty("paths").GetProperty(path).GetProperty(method).GetProperty("responses").GetProperty(status);

        Assert.True(response.TryGetProperty("content", out var content), $"{method} {path} {status} declares no response body");
        var schema = content.GetProperty("application/json").GetProperty("schema");
        Assert.True(schema.GetRawText().Contains("$ref", StringComparison.Ordinal), $"{method} {path} {status} response schema is not a named type: {schema.GetRawText()}");
    }

    private static string OpenApiPath()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "openapi", "BackupPlatform.Api.json");
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("openapi/BackupPlatform.Api.json was not found above " + AppContext.BaseDirectory);
    }
}
