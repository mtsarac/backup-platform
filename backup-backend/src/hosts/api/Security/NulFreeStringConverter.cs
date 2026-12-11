using System.Text.Json;
using System.Text.Json.Serialization;

namespace BackupPlatform.Api.Security;

public sealed class NulFreeStringConverter(IHttpContextAccessor accessor) : JsonConverter<string>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => NulFree(reader.GetString());

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);

    public override string ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => NulFree(reader.GetString())!;

    public override void WriteAsPropertyName(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WritePropertyName(value);

    private string? NulFree(string? value) =>
        value is not null && value.Contains('\0') && accessor.HttpContext?.Request.Path.StartsWithSegments("/api/agent") != true
            ? throw new JsonException("A string must not contain a NUL character.")
            : value;
}
