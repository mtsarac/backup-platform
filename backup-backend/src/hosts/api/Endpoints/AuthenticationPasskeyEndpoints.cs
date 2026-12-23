using BackupPlatform.Api.Security;
using BackupPlatform.Application.Identity;
using BackupPlatform.Identity;
namespace BackupPlatform.Api.Endpoints;

internal static class AuthenticationPasskeyEndpoints
{
    private static IResult PasskeysNotConfigured => Results.Json(new { error = "passkeys_not_configured" }, statusCode: StatusCodes.Status503ServiceUnavailable);

    internal static async Task<IResult> ListPasskeysAsync(HttpContext context, IIdentityStore store)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out _)) return Results.Unauthorized();
        var passkeys = await store.ListPasskeysAsync(userId!, context.RequestAborted);
        return Results.Ok(passkeys.Select(p => new PasskeyResponse(p.Id, p.Name, p.CreatedAt, p.LastUsedAt)));
    }

    internal static async Task<IResult> CreatePasskeyRegistrationOptionsAsync(HttpContext context, PasskeyService passkeyService)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out _)) return Results.Unauthorized();
        try
        {
            var (options, challengeId) = await passkeyService.CreateRegistrationOptionsAsync(userId!, context, context.RequestAborted);
            return Results.Ok(new PasskeyOptionsResponse(options, challengeId));
        }
        catch (PasskeysNotConfiguredException) { return PasskeysNotConfigured; }
    }

    internal static async Task<IResult> RegisterPasskeyAsync(RegisterPasskeyRequest request, HttpContext context, PasskeyService passkeyService, ILogger<PasskeyService> logger)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out _)) return Results.Unauthorized();
        if (string.IsNullOrWhiteSpace(request.Name)) return Results.BadRequest(new { error = "invalid_request", message = "Passkey name is required." });
        try
        {
            var result = await passkeyService.RegisterPasskeyAsync(
                userId!,
                request.ChallengeId,
                request.Name,
                request.Response,
                request.CurrentPassword,
                request.VerificationChallengeId,
                request.VerificationResponse,
                context,
                context.RequestAborted);

            return result.Status switch
            {
                PasskeyManagementStatus.Succeeded when result.Credential is { } credential =>
                    Results.Json(new RegisteredPasskeyResponse(credential.Id, credential.Name, credential.CreatedAt, result.RecoveryCodes ?? []), statusCode: StatusCodes.Status201Created),
                PasskeyManagementStatus.InvalidPassword =>
                    Results.BadRequest(new { error = "invalid_password", message = "Current password is incorrect." }),
                PasskeyManagementStatus.Throttled =>
                    Results.Json(new { error = "too_many_attempts", message = "Too many failed attempts. Try again later." }, statusCode: StatusCodes.Status429TooManyRequests),
                _ =>
                    Results.BadRequest(new { error = "authentication_failed", message = "Security verification failed or invalid challenge." })
            };
        }
        catch (PasskeysNotConfiguredException) { return PasskeysNotConfigured; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Passkey registration failed with {ExceptionType} for request {RequestId}.", ex.GetType().Name, context.TraceIdentifier);
            return Results.BadRequest(new { error = "authentication_failed", message = "Security verification failed or invalid challenge." });
        }
    }

    internal static async Task<IResult> RemovePasskeyAsync(Guid id, RemovePasskeyRequest request, HttpContext context, PasskeyService passkeyService, IIdentityStore store)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out _)) return Results.Unauthorized();
        var existing = await store.FindPasskeyByIdAsync(id, userId!, context.RequestAborted);
        if (existing is null) return Results.NotFound();

        var status = await passkeyService.RemovePasskeyAsync(userId!, id, request.CurrentPassword, request.VerificationChallengeId, request.VerificationResponse, context, context.RequestAborted);
        return status switch
        {
            PasskeyManagementStatus.Succeeded => Results.NoContent(),
            PasskeyManagementStatus.InvalidPassword => Results.BadRequest(new { error = "invalid_password", message = "Current password is incorrect." }),
            PasskeyManagementStatus.Throttled => Results.Json(new { error = "too_many_attempts", message = "Too many failed attempts. Try again later." }, statusCode: StatusCodes.Status429TooManyRequests),
            _ => Results.BadRequest(new { error = "authentication_failed", message = "Security verification failed." })
        };
    }

    internal static async Task<IResult> CreatePasskeyLoginOptionsAsync(PasskeyLoginOptionsRequest? request, HttpContext context, PasskeyService passkeyService)
    {
        try
        {
            var (options, challengeId) = await passkeyService.CreateLoginOptionsAsync(request?.LoginIdentifier, context, context.RequestAborted);
            return Results.Ok(new PasskeyOptionsResponse(options, challengeId));
        }
        catch (PasskeysNotConfiguredException) { return PasskeysNotConfigured; }
    }

    internal static async Task<IResult> PasskeyLoginAsync(PasskeyLoginRequest request, HttpContext context, PasskeyService passkeyService, ILoginThrottle throttle)
    {
        var ip = context.Connection.RemoteIpAddress?.ToString();
        if (await throttle.RetryAfterAsync("passkey_assertion", null, ip, context.RequestAborted) is { } wait)
        {
            context.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Results.Json(new { error = "Too many failed attempts. Try again later." }, statusCode: StatusCodes.Status429TooManyRequests);
        }

        var session = await passkeyService.LoginWithPasskeyAsync(
            request.ChallengeId,
            request.Response,
            request.RememberMe,
            context,
            context.RequestAborted);

        if (session is null)
        {
            return context.Response.Headers.RetryAfter.Count > 0
                ? Results.Json(new { error = "Too many failed attempts. Try again later." }, statusCode: StatusCodes.Status429TooManyRequests)
                : Results.Json(new { error = "Invalid passkey assertion or account disabled." }, statusCode: StatusCodes.Status401Unauthorized);
        }

        return Results.NoContent();
    }

    internal static async Task<IResult> CreateSecondFactorOptionsAsync(HttpContext context, PasskeyService passkeyService, ILogger<PasskeyService> logger)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out var sessionId)) return Results.Unauthorized();
        try
        {
            var (options, challengeId) = await passkeyService.CreateSecondFactorOptionsAsync(userId!, sessionId, context, context.RequestAborted);
            return Results.Ok(new PasskeyOptionsResponse(options, challengeId));
        }
        catch (PasskeysNotConfiguredException) { return PasskeysNotConfigured; }
        catch (PasskeyNotEnrolledException) { return Results.BadRequest(new { error = "passkey_not_enrolled", message = "User has no registered passkeys." }); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Passkey second factor options failed with {ExceptionType} for request {RequestId}.", ex.GetType().Name, context.TraceIdentifier);
            return Results.BadRequest(new { error = "authentication_failed", message = "Security verification failed." });
        }
    }

    internal static async Task<IResult> VerifySecondFactorAsync(SecondFactorVerifyRequest request, HttpContext context, PasskeyService passkeyService, ILoginThrottle throttle)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out var sessionId)) return Results.Unauthorized();
        var ip = context.Connection.RemoteIpAddress?.ToString();

        if (await throttle.RetryAfterAsync("passkey_assertion", null, ip, context.RequestAborted) is { } wait)
        {
            context.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Results.Json(new { error = "Too many failed attempts. Try again later." }, statusCode: StatusCodes.Status429TooManyRequests);
        }

        var success = await passkeyService.VerifySecondFactorAsync(
            userId!,
            sessionId,
            request.ChallengeId,
            request.Response,
            context,
            context.RequestAborted);

        if (!success)
        {
            return context.Response.Headers.RetryAfter.Count > 0
                ? Results.Json(new { error = "Too many failed attempts. Try again later." }, statusCode: StatusCodes.Status429TooManyRequests)
                : Results.Json(new { error = "Invalid passkey assertion." }, statusCode: StatusCodes.Status401Unauthorized);
        }

        return Results.NoContent();
    }
}
