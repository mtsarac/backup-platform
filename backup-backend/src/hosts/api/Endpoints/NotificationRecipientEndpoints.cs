using System.Net;
using BackupPlatform.Api.Notifications;
using BackupPlatform.Api.Security;
using BackupPlatform.Notifications;
using Microsoft.AspNetCore.Mvc;

namespace BackupPlatform.Api.Endpoints;

public static class NotificationRecipientEndpoints
{
    private const string Script =
        "var t=new URLSearchParams(location.hash.slice(1)).get('token');" +
        "if(t){document.getElementById('t').value=t;document.getElementById('f').hidden=false;history.replaceState(null,'',location.pathname)}" +
        "else{document.getElementById('m').textContent='This link is incomplete or has expired.'}";

    private const string ScriptPolicy =
        "default-src 'none'; style-src 'unsafe-inline'; script-src 'self'; img-src data:; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";

    public static IEndpointRouteBuilder MapNotificationRecipientEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var recipient = endpoints.MapGroup("/api/notifications/recipient").AllowAnonymous();
        recipient.MapGet("/script.js", () => Results.Content(Script, "application/javascript; charset=utf-8"));
        recipient.MapGet("/{route}", PageAsync);
        recipient.MapPost("/{route}", ApplyAsync).WithMetadata(new TokenOnlyEndpoint(), new RequestSizeLimitAttribute(4096));
        return endpoints;
    }

    private static IResult PageAsync(string route, HttpContext context)
    {
        if (!TryAction(route, out var action)) return Results.NotFound();
        var (question, button) = action == RecipientAction.Confirm
            ? ("Confirm that you want to receive Backup Platform alert emails at this address.", "Confirm")
            : ("Stop Backup Platform alert emails to this address.", "Unsubscribe");
        Headers(context, ScriptPolicy);
        var html = Document($"<p id=\"m\">{WebUtility.HtmlEncode(question)}</p><form id=\"f\" method=\"post\" hidden><input type=\"hidden\" id=\"t\" name=\"token\">" +
                            $"<button type=\"submit\">{WebUtility.HtmlEncode(button)}</button></form><noscript><p>Enable JavaScript to continue.</p></noscript><script src=\"/api/notifications/recipient/script.js\"></script>");
        return Results.Content(html, "text/html; charset=utf-8");
    }

    private static async Task<IResult> ApplyAsync(string route, HttpContext context, NotificationRecipientService service, RecipientLinkThrottle throttle, CancellationToken cancellationToken)
    {
        if (!TryAction(route, out var action)) return Results.NotFound();
        var token = context.Request.Query["token"].ToString();
        if (token.Length == 0 && context.Request.HasFormContentType)
        {
            try { token = (await context.Request.ReadFormAsync(cancellationToken))["token"].ToString(); }
            catch (InvalidDataException) { }
        }

        var client = RecipientLinkThrottle.ClientKey(context);
        if (service.Inspect(token) is not { } claim || claim.Action != action)
        {
            if (throttle.IsBlocked(client)) return Limited(context, throttle);
            throttle.RecordInvalid(client);
            return Message(context, StatusCodes.Status400BadRequest, "This link is invalid or has expired.");
        }
        if (!throttle.TryAcquire(token)) return Limited(context, throttle);

        return await service.ApplyAsync(token, cancellationToken) switch
        {
            RecipientOutcome.Confirmed => Message(context, StatusCodes.Status200OK, "Thank you. This address will receive Backup Platform alert emails."),
            RecipientOutcome.Unsubscribed => Message(context, StatusCodes.Status200OK, "You are unsubscribed. No further Backup Platform alert emails will be sent to this address."),
            RecipientOutcome.Gone => Message(context, StatusCodes.Status404NotFound, "This link no longer applies."),
            _ => Message(context, StatusCodes.Status400BadRequest, "This link is invalid or has expired.")
        };
    }

    private static bool TryAction(string route, out RecipientAction action)
    {
        action = route switch { "confirm" => RecipientAction.Confirm, "unsubscribe" => RecipientAction.Unsubscribe, _ => 0 };
        return action != 0;
    }

    private static IResult Limited(HttpContext context, RecipientLinkThrottle throttle)
    {
        context.Response.Headers.RetryAfter = ((int)Math.Ceiling(throttle.RetryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Message(context, StatusCodes.Status429TooManyRequests, "Too many requests. Try again in a minute.");
    }

    private static void Headers(HttpContext context, string contentSecurityPolicy)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers.ContentSecurityPolicy = contentSecurityPolicy;
    }

    private static IResult Message(HttpContext context, int status, string message)
    {
        Headers(context, "default-src 'none'; style-src 'unsafe-inline'; img-src data:; frame-ancestors 'none'; base-uri 'none'");
        return Results.Content(Document($"<p>{WebUtility.HtmlEncode(message)}</p>"), "text/html; charset=utf-8", statusCode: status);
    }

    private static string Document(string body) =>
        "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>Backup Platform</title><link rel=\"icon\" href=\"data:,\">" +
        "<style>body{font:16px system-ui,sans-serif;max-width:32rem;margin:4rem auto;padding:0 1rem}button{font:inherit;padding:.5rem 1.2rem}</style></head>" +
        $"<body><h1>Backup Platform</h1>{body}</body></html>";
}
