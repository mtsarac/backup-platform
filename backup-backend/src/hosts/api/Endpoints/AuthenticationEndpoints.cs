using BackupPlatform.Api.Security;

namespace BackupPlatform.Api.Endpoints;

public static class AuthenticationEndpoints
{
    public static IEndpointRouteBuilder MapAuthenticationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var auth = endpoints.MapGroup("/api/auth").WithTags("AuthenticationEndpoints");
        auth.MapGet("/antiforgery", AuthenticationSignInEndpoints.GetAntiforgeryToken).AllowAnonymous().WithMetadata(new RestrictedSessionAllowed()).Produces<AntiforgeryTokenResponse>();
        auth.MapGet("/session", AuthenticationSignInEndpoints.GetSessionAsync).AllowAnonymous().WithMetadata(new RestrictedSessionAllowed()).Produces<SessionResponse>();
        auth.MapPost("/login", AuthenticationSignInEndpoints.LoginAsync).AllowAnonymous().Produces<LoginChallengeResponse>();
        auth.MapPost("/logout", AuthenticationSignInEndpoints.LogoutAsync).RequireAuthorization().WithMetadata(new RestrictedSessionAllowed());
        auth.MapGet("/sessions", AuthenticationSignInEndpoints.ListSessionsAsync).RequireAuthorization().Produces<AccountSessionResponse[]>();
        auth.MapDelete("/sessions/{id:guid}", AuthenticationSignInEndpoints.EndSessionAsync).RequireAuthorization();
        auth.MapDelete("/sessions", AuthenticationSignInEndpoints.EndAllSessionsAsync).RequireAuthorization();

        auth.MapPost("/second-factor/totp", AuthenticationMfaEndpoints.VerifyTotpSecondFactorAsync).RequireAuthorization().WithMetadata(new RestrictedSessionAllowed());
        auth.MapPost("/second-factor/recovery-code", AuthenticationMfaEndpoints.VerifyRecoveryCodeSecondFactorAsync).RequireAuthorization().WithMetadata(new RestrictedSessionAllowed());

        auth.MapGet("/security", AuthenticationMfaEndpoints.GetSecurityStatusAsync).RequireAuthorization().Produces<SecurityStatusResponse>();
        auth.MapPost("/security/totp/setup", AuthenticationMfaEndpoints.SetupTotpAsync).RequireAuthorization().Produces<TotpSetupResponse>();
        auth.MapPost("/security/totp/enroll", AuthenticationMfaEndpoints.EnrollTotpAsync).RequireAuthorization().Produces<RecoveryCodesResponse>();
        auth.MapPost("/security/totp/remove", AuthenticationMfaEndpoints.RemoveTotpAsync).RequireAuthorization();
        auth.MapPost("/security/recovery-codes/regenerate", AuthenticationMfaEndpoints.RegenerateRecoveryCodesAsync).RequireAuthorization().Produces<RecoveryCodesResponse>();
        auth.MapGet("/passkeys", AuthenticationPasskeyEndpoints.ListPasskeysAsync).RequireAuthorization().Produces<PasskeyResponse[]>();
        auth.MapPost("/passkeys/register/options", AuthenticationPasskeyEndpoints.CreatePasskeyRegistrationOptionsAsync).RequireAuthorization().Produces<PasskeyOptionsResponse>();
        auth.MapPost("/passkeys/register", AuthenticationPasskeyEndpoints.RegisterPasskeyAsync).RequireAuthorization().Produces<RegisteredPasskeyResponse>(StatusCodes.Status201Created);
        auth.MapDelete("/passkeys/{id:guid}", AuthenticationPasskeyEndpoints.RemovePasskeyAsync).RequireAuthorization();
        auth.MapPost("/passkeys/login/options", AuthenticationPasskeyEndpoints.CreatePasskeyLoginOptionsAsync).AllowAnonymous().RequireRateLimiting(AgentRateLimitOptions.Policies.PasskeyLoginOptions).Produces<PasskeyOptionsResponse>();
        auth.MapPost("/passkeys/login", AuthenticationPasskeyEndpoints.PasskeyLoginAsync).AllowAnonymous();
        auth.MapPost("/passkeys/second-factor/options", AuthenticationPasskeyEndpoints.CreateSecondFactorOptionsAsync).RequireAuthorization().WithMetadata(new RestrictedSessionAllowed()).Produces<PasskeyOptionsResponse>();
        auth.MapPost("/passkeys/second-factor", AuthenticationPasskeyEndpoints.VerifySecondFactorAsync).RequireAuthorization().WithMetadata(new RestrictedSessionAllowed());
        auth.MapPost("/change-password", AuthenticationPasswordEndpoints.ChangePasswordAsync).RequireAuthorization().WithMetadata(new RestrictedSessionAllowed()).Produces<LoginChallengeResponse>();
        auth.MapGet("/email-recovery", AuthenticationPasswordEndpoints.GetEmailRecoveryAsync).AllowAnonymous().Produces<EmailRecoveryResponse>();
        auth.MapPost("/password-reset/request", AuthenticationPasswordEndpoints.RequestPasswordResetAsync).AllowAnonymous();
        auth.MapPost("/password-reset/complete", AuthenticationPasswordEndpoints.CompletePasswordResetAsync).AllowAnonymous();
        auth.MapPost("/email-verification/request", AuthenticationPasswordEndpoints.RequestEmailVerificationAsync).RequireAuthorization();
        auth.MapPost("/email-verification/confirm", AuthenticationPasswordEndpoints.ConfirmEmailVerificationAsync).AllowAnonymous();
        return endpoints;
    }
}
