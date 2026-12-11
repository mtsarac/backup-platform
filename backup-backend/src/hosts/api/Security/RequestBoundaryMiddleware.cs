namespace BackupPlatform.Api.Security;

public sealed class RequestBoundaryMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        foreach (var (name, value) in context.Request.RouteValues)
        {
            if (value is string text && IsEmptyGuid(text))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }
        }
        foreach (var (name, values) in context.Request.Query)
        {
            if (name.Contains('\0') || values.Any(value => value is not null && (value.Contains('\0') || IsEmptyGuid(value)))) return Refuse(context, name);
        }
        return next(context);
    }

    private static bool IsEmptyGuid(string text) => Guid.TryParse(text, out var id) && id == Guid.Empty;

    private static Task Refuse(HttpContext context, string field)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return context.Response.WriteAsJsonAsync(new { error = "invalid_request", field, code = "invalid_value" });
    }
}
