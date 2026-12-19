using System.Security.Claims;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using AuthenticationService = BackupPlatform.Identity.AuthenticationService;

namespace BackupPlatform.Api.Endpoints;

internal static class AuthenticationSignInEndpoints
{
    internal static IResult GetAntiforgeryToken(HttpContext context, IAntiforgery antiforgery)
    {
        var tokens = antiforgery.GetAndStoreTokens(context);
        return Results.Ok(new AntiforgeryTokenResponse(tokens.RequestToken!, "X-CSRF-TOKEN"));
    }

    internal static async Task<IResult> GetSessionAsync(HttpContext context, ICurrentUser currentUser, IUserAccessStore userAccessStore, CancellationToken cancellationToken)
    {
        if (context.Features.Get<BrowserSessionState>() is { Value: not SessionAuthenticationState.FullyAuthenticated })
        {
            return Results.Ok(new SessionResponse(false, true, null));
        }
        if (currentUser.UserId is not { } userId)
        {
            return Results.Ok(new SessionResponse(false, null, null));
        }
        var profile = await userAccessStore.GetUserAsync(userId, cancellationToken);
        if (profile is null)
        {
            return Results.Ok(new SessionResponse(false, null, null));
        }
        return Results.Ok(new SessionResponse(true, null, UserProfileResponse.From(profile)));
    }

    internal static async Task<IResult> LoginAsync(LoginRequest request, HttpContext context, AuthenticationService authenticationService, IIdentityStore identityStore, ILoginThrottle throttle, TimeProvider clock)
    {
        var ip = context.Connection.RemoteIpAddress?.ToString();
        if (await throttle.RetryAfterAsync("login", null, ip, context.RequestAborted) is { } wait)
        {
            context.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Results.Json(new { error = "Too many failed login attempts. Try again later." }, statusCode: StatusCodes.Status429TooManyRequests);
        }
        string? normalized = null;
        try
        {
            normalized = request.LoginIdentifier?.Contains('@') == true
                ? LoginIdentifierNormalizer.NormalizeEmail(request.LoginIdentifier)
                : LoginIdentifierNormalizer.TryNormalize(request.LoginIdentifier, out var login) ? login : null;
        }
        catch (ArgumentException) { }
        var credential = normalized is null ? null : await identityStore.FindCredentialAsync(normalized, context.RequestAborted);
        var account = credential?.NormalizedLoginIdentifier ?? normalized;
        if (await throttle.RetryAfterAsync("login", account, null, context.RequestAborted) is not null)
            return Results.Json(new { error = "Invalid login identifier or password." }, statusCode: StatusCodes.Status401Unauthorized);
        var device = context.Request.Headers.UserAgent.ToString();
        if (device.Length > 512) device = device[..512];
        var session = await authenticationService.LoginAsync(request.LoginIdentifier ?? "", request.Password, request.RememberMe, device, ip ?? "", context.RequestAborted);
        if (session is null)
        {
            await throttle.FailedAsync("login", account, ip, context.RequestAborted);
            if (credential is not null && await throttle.RetryAfterAsync("login", account, null, context.RequestAborted) is not null)
                await identityStore.RecordRepeatedLoginFailuresAsync(credential.UserId, clock.GetUtcNow(), context.RequestAborted);
            return Results.Json(new { error = "Invalid login identifier or password." }, statusCode: StatusCodes.Status401Unauthorized);
        }
        await throttle.SucceededAsync("login", account, ip, context.RequestAborted);
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, session.UserId.Value.ToString("D")),
            new Claim(BrowserAuthentication.SessionClaimType, session.SessionId.ToString("D"))
        ], BrowserAuthentication.Scheme);
        await context.SignInAsync(BrowserAuthentication.Scheme, new ClaimsPrincipal(identity), new AuthenticationProperties
        {
            IsPersistent = request.RememberMe,
            AllowRefresh = false
        });
        if (session.PasswordChangeRequired)
        {
            return Results.Ok(new LoginChallengeResponse(PasswordChangeRequired: true, RequiresPasswordChange: true));
        }
        if (session.SecondFactorRequired)
        {
            var methods = await AuthenticationMfaEndpoints.GetSecondFactorMethodsAsync(identityStore, session.UserId, context.RequestAborted);
            return Results.Ok(new LoginChallengeResponse(SecondFactorRequired: true, RequiresSecondFactor: true, Methods: methods));
        }
        return Results.NoContent();
    }

    internal static async Task<IResult> LogoutAsync(HttpContext context, IIdentityStore identityStore, TimeProvider clock)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out var sessionId))
        {
            return Results.Unauthorized();
        }
        await identityStore.EndSessionAsync(sessionId, userId!, clock.GetUtcNow(), context.RequestAborted);
        await context.SignOutAsync(BrowserAuthentication.Scheme);
        return Results.NoContent();
    }

    internal static async Task<IResult> ListSessionsAsync(HttpContext context, IIdentityStore store, TimeProvider clock)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out var current)) return Results.Unauthorized();
        var sessions = await store.ListSessionsAsync(userId!, clock.GetUtcNow(), context.RequestAborted);
        return Results.Ok(sessions.Select(session => new AccountSessionResponse(session.Id, session.Device, session.IpAddress, session.LastActivityAt, session.Id == current)));
    }

    internal static async Task<IResult> EndSessionAsync(Guid id, HttpContext context, IIdentityStore store, TimeProvider clock)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out var current)) return Results.Unauthorized();
        if (!await store.EndSessionAsync(id, userId!, clock.GetUtcNow(), context.RequestAborted)) return Results.NotFound();
        if (id == current) await context.SignOutAsync(BrowserAuthentication.Scheme);
        return Results.NoContent();
    }

    internal static async Task<IResult> EndAllSessionsAsync(HttpContext context, IIdentityStore store, TimeProvider clock)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out _)) return Results.Unauthorized();
        await store.EndAllSessionsAsync(userId!, clock.GetUtcNow(), context.RequestAborted);
        await context.SignOutAsync(BrowserAuthentication.Scheme);
        return Results.NoContent();
    }
}
