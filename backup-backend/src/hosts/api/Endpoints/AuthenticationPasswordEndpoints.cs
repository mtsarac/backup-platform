using BackupPlatform.Api.Security;
using BackupPlatform.Application.Identity;
using BackupPlatform.Identity;

namespace BackupPlatform.Api.Endpoints;

internal static class AuthenticationPasswordEndpoints
{
    private static readonly IResult EmailRecoveryUnavailable = Results.Json(new { error = "email_recovery_unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);

    internal static async Task<IResult> GetEmailRecoveryAsync(AccountEmailService service, CancellationToken cancellationToken) =>
        Results.Ok(new EmailRecoveryResponse(await service.IsAvailableAsync(cancellationToken)));

    internal static async Task<IResult> RequestPasswordResetAsync(PasswordResetRequest? request, HttpContext context, AccountEmailService service, ILoginThrottle throttle)
    {
        if (!await service.IsAvailableAsync(context.RequestAborted)) return EmailRecoveryUnavailable;
        var ip = context.Connection.RemoteIpAddress?.ToString();
        var identifier = request?.LoginIdentifier;
        if (await throttle.RetryAfterAsync("password-reset", identifier, ip, context.RequestAborted) is { } wait)
        {
            context.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Results.Json(new { error = "Too many requests. Try again later." }, statusCode: StatusCodes.Status429TooManyRequests);
        }
        await throttle.FailedAsync("password-reset", identifier, ip, context.RequestAborted);
        await service.RequestPasswordResetAsync(identifier, context.RequestAborted, context.Request.Headers.AcceptLanguage.ToString());
        return Results.Accepted(null, new { accepted = true });
    }

    internal static async Task<IResult> CompletePasswordResetAsync(PasswordResetCompletionRequest? request, AccountEmailService service, CancellationToken cancellationToken)
    {
        var (result, failureReason) = await service.CompletePasswordResetAsync(request?.Token, request?.NewPassword, cancellationToken);
        return result switch
        {
            PasswordResetResult.Completed => Results.NoContent(),
            PasswordResetResult.InvalidPassword => Results.BadRequest(new { error = failureReason, message = "The new password does not meet the password policy." }),
            _ => Results.BadRequest(new { error = "invalid_token", message = "The reset link is invalid or has expired." })
        };
    }

    internal static async Task<IResult> RequestEmailVerificationAsync(HttpContext context, AccountEmailService service)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out _)) return Results.Unauthorized();
        if (!await service.IsAvailableAsync(context.RequestAborted)) return EmailRecoveryUnavailable;
        return await service.SendVerificationAsync(userId!, context.RequestAborted, context.Request.Headers.AcceptLanguage.ToString())
            ? Results.Accepted(null, new { accepted = true })
            : Results.Conflict(new { error = "email_not_verifiable" });
    }

    internal static async Task<IResult> ConfirmEmailVerificationAsync(EmailVerificationConfirmationRequest? request, AccountEmailService service, CancellationToken cancellationToken) =>
        await service.ConfirmEmailAsync(request?.Token, cancellationToken)
            ? Results.NoContent()
            : Results.BadRequest(new { error = "invalid_token", message = "The verification link is invalid or has expired." });

    internal static async Task<IResult> ChangePasswordAsync(
        ChangePasswordRequest request, HttpContext context, IIdentityStore identityStore, PasswordHashService passwordHasher, ILoginThrottle throttle, TimeProvider clock)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out var sessionId))
        {
            return Results.Unauthorized();
        }
        if (context.Features.Get<BrowserSessionState>() is { Value: SessionAuthenticationState.SecondFactorPending })
        {
            return Results.Json(new { error = "second_factor_required" }, statusCode: StatusCodes.Status403Forbidden);
        }
        if (string.IsNullOrWhiteSpace(request?.CurrentPassword) || string.IsNullOrWhiteSpace(request?.NewPassword))
        {
            return Results.BadRequest(new { error = "invalid_request", message = "Both current and new passwords are required." });
        }
        var credential = await identityStore.FindCredentialByUserIdAsync(userId!, context.RequestAborted);
        if (credential is null) return Results.Unauthorized();
        var account = credential.NormalizedLoginIdentifier;
        var ip = context.Connection.RemoteIpAddress?.ToString();
        if (await throttle.RetryAfterAsync("login", account, ip, context.RequestAborted) is { } wait)
        {
            context.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Results.Json(new { error = "too_many_attempts" }, statusCode: StatusCodes.Status429TooManyRequests);
        }
        if (passwordHasher.Verify(userId!, credential.PasswordHash, request.CurrentPassword) == Microsoft.AspNetCore.Identity.PasswordVerificationResult.Failed)
        {
            await throttle.FailedAsync("login", account, ip, context.RequestAborted);
            return Results.BadRequest(new { error = "invalid_password", message = "Current password is incorrect." });
        }
        await throttle.SucceededAsync("login", account, ip, context.RequestAborted);
        if (string.Equals(request.CurrentPassword.Trim(), request.NewPassword.Trim(), StringComparison.Ordinal))
        {
            return Results.BadRequest(new { error = "password_same_as_current", message = "The new password cannot equal the current password." });
        }
        if (!PasswordPolicy.Validate(request.NewPassword, out var failureReason))
        {
            return Results.BadRequest(new { error = failureReason, message = "The new password does not meet the password policy." });
        }
        var newHash = passwordHasher.Hash(userId!, request.NewPassword);
        var now = clock.GetUtcNow();
        await identityStore.ChangePasswordAsync(userId!, newHash, sessionId, now, context.RequestAborted);
        var methods = await AuthenticationMfaEndpoints.GetSecondFactorMethodsAsync(identityStore, userId!, context.RequestAborted);
        var hasSecondFactor = methods.Length > 0;
        var nextState = hasSecondFactor ? SessionAuthenticationState.SecondFactorPending : SessionAuthenticationState.FullyAuthenticated;
        await identityStore.SetSessionStateAsync(sessionId, userId!, nextState, context.RequestAborted);
        return Results.Ok(new LoginChallengeResponse(SecondFactorRequired: hasSecondFactor, RequiresSecondFactor: hasSecondFactor, Methods: methods));
    }
}
