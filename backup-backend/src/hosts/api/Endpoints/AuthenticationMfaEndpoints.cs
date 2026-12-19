using System.Globalization;
using System.Security.Cryptography;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Identity;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Identity;
using Microsoft.AspNetCore.DataProtection;
using QRCoder;

namespace BackupPlatform.Api.Endpoints;

internal static class AuthenticationMfaEndpoints
{
    internal static async Task<string[]> GetSecondFactorMethodsAsync(IIdentityStore identityStore, UserId userId, CancellationToken cancellationToken)
    {
        var hasTotp = await identityStore.FindTotpCredentialAsync(userId, cancellationToken) is not null;
        var hasPasskeys = await identityStore.HasPasskeysAsync(userId, cancellationToken);
        var methods = new List<string>(3);
        if (hasTotp) methods.Add("totp");
        if (hasPasskeys) methods.Add("passkey");
        if (hasTotp || hasPasskeys) methods.Add("recovery");
        return methods.ToArray();
    }

    internal static async Task<IResult> VerifyTotpSecondFactorAsync(
        TotpVerificationRequest request,
        HttpContext context,
        IIdentityStore identityStore,
        ILoginThrottle throttle,
        IDataProtectionProvider dataProtection,
        TimeProvider clock)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out var sessionId))
            return Results.Unauthorized();

        if (context.Features.Get<BrowserSessionState>() is not { Value: SessionAuthenticationState.SecondFactorPending })
            return Results.BadRequest(new { error = "Second factor verification is not pending." });

        var credential = await identityStore.FindCredentialByUserIdAsync(userId!, context.RequestAborted);
        var account = credential?.NormalizedLoginIdentifier;
        var ip = context.Connection.RemoteIpAddress?.ToString();

        if (await throttle.RetryAfterAsync("totp", account, ip, context.RequestAborted) is { } wait)
        {
            context.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return Results.Json(new { error = "Too many failed attempts. Try again later." }, statusCode: StatusCodes.Status429TooManyRequests);
        }

        var totpCred = await identityStore.FindTotpCredentialAsync(userId!, context.RequestAborted);
        if (totpCred is null)
        {
            await throttle.FailedAsync("totp", account, ip, context.RequestAborted);
            return Results.Json(new { error = "TOTP is not enrolled." }, statusCode: StatusCodes.Status400BadRequest);
        }

        var protector = dataProtection.CreateProtector("BackupPlatform.Identity.Totp.v1");
        string secretBase32;
        try
        {
            secretBase32 = protector.Unprotect(totpCred.EncryptedSecret);
        }
        catch
        {
            return Results.Json(new { error = "Failed to decrypt TOTP secret." }, statusCode: StatusCodes.Status500InternalServerError);
        }

        var secretBytes = Totp.DecodeBase32(secretBase32);
        if (!Totp.VerifyCode(secretBytes, request.Code, clock.GetUtcNow(), totpCred.LastUsedEpochStep, out var matchedStep))
        {
            await throttle.FailedAsync("totp", account, ip, context.RequestAborted);
            return Results.Json(new { error = "Invalid verification code." }, statusCode: StatusCodes.Status401Unauthorized);
        }

        if (!await identityStore.TryUseTotpStepAsync(userId!, matchedStep, context.RequestAborted))
        {
            await throttle.FailedAsync("totp", account, ip, context.RequestAborted);
            return Results.Json(new { error = "Verification code has already been used." }, statusCode: StatusCodes.Status401Unauthorized);
        }

        await throttle.SucceededAsync("totp", account, ip, context.RequestAborted);
        await identityStore.SetSessionStateAsync(sessionId, userId!, SessionAuthenticationState.FullyAuthenticated, context.RequestAborted);
        return Results.NoContent();
    }

    internal static async Task<IResult> VerifyRecoveryCodeSecondFactorAsync(
        RecoveryCodeVerificationRequest request,
        HttpContext context,
        IIdentityStore identityStore,
        ILoginThrottle throttle,
        TimeProvider clock)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out var sessionId))
            return Results.Unauthorized();

        if (context.Features.Get<BrowserSessionState>() is not { Value: SessionAuthenticationState.SecondFactorPending })
            return Results.BadRequest(new { error = "Second factor verification is not pending." });

        var credential = await identityStore.FindCredentialByUserIdAsync(userId!, context.RequestAborted);
        var account = credential?.NormalizedLoginIdentifier;
        var ip = context.Connection.RemoteIpAddress?.ToString();

        if (await throttle.RetryAfterAsync("recovery", account, ip, context.RequestAborted) is { } wait)
        {
            context.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return Results.Json(new { error = "Too many failed recovery code attempts. Try again later." }, statusCode: StatusCodes.Status429TooManyRequests);
        }

        if (string.IsNullOrWhiteSpace(request.RecoveryCode))
        {
            await throttle.FailedAsync("recovery", account, ip, context.RequestAborted);
            return Results.Json(new { error = "Invalid recovery code." }, statusCode: StatusCodes.Status401Unauthorized);
        }

        var hash = Totp.HashRecoveryCode(userId!, request.RecoveryCode);
        var redeemed = await identityStore.TryRedeemRecoveryCodeAsync(userId!, hash, clock.GetUtcNow(), context.RequestAborted);
        if (!redeemed)
        {
            await throttle.FailedAsync("recovery", account, ip, context.RequestAborted);
            return Results.Json(new { error = "Invalid or already used recovery code." }, statusCode: StatusCodes.Status401Unauthorized);
        }

        await throttle.SucceededAsync("recovery", account, ip, context.RequestAborted);
        await identityStore.SetSessionStateAsync(sessionId, userId!, SessionAuthenticationState.FullyAuthenticated, context.RequestAborted);
        return Results.NoContent();
    }

    internal static async Task<IResult> GetSecurityStatusAsync(
        HttpContext context,
        IIdentityStore identityStore)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out _))
            return Results.Unauthorized();

        var hasTotp = await identityStore.FindTotpCredentialAsync(userId!, context.RequestAborted) is not null;
        var hasPasskeys = await identityStore.HasPasskeysAsync(userId!, context.RequestAborted);
        var recoveryCodesCount = await identityStore.GetRemainingRecoveryCodesCountAsync(userId!, context.RequestAborted);
        var credential = await identityStore.FindCredentialByUserIdAsync(userId!, context.RequestAborted);
        return Results.Ok(new SecurityStatusResponse(hasTotp, hasPasskeys, recoveryCodesCount, credential?.Email is not null, credential?.EmailVerifiedAt is not null));
    }

    internal static async Task<IResult> SetupTotpAsync(
        HttpContext context,
        IIdentityStore identityStore,
        IDataProtectionProvider dataProtection,
        TimeProvider clock)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out _))
            return Results.Unauthorized();

        var credential = await identityStore.FindCredentialByUserIdAsync(userId!, context.RequestAborted);
        if (credential is null) return Results.Unauthorized();

        var secretBytes = RandomNumberGenerator.GetBytes(20);
        var secretBase32 = Totp.EncodeBase32(secretBytes);
        var label = Uri.EscapeDataString(credential.LoginIdentifier);
        var qrUri = $"otpauth://totp/BackupPlatform:{label}?secret={secretBase32}&issuer=BackupPlatform&algorithm=SHA1&digits=6&period=30";

        using var qrGenerator = new QRCodeGenerator();
        using var qrData = qrGenerator.CreateQrCode(qrUri, QRCodeGenerator.ECCLevel.M);
        var qrSvg = new SvgQRCode(qrData).GetGraphic(20);

        var setupProtector = dataProtection.CreateProtector("BackupPlatform.Identity.TotpSetup.v1");
        var expiresAt = clock.GetUtcNow().AddMinutes(15).ToUnixTimeSeconds();
        var payload = $"{userId!.Value:D}|{secretBase32}|{expiresAt}";
        var setupToken = setupProtector.Protect(payload);

        return Results.Ok(new TotpSetupResponse(setupToken, secretBase32, qrUri, qrSvg));
    }

    internal static async Task<IResult> EnrollTotpAsync(
        EnrollTotpRequest request,
        HttpContext context,
        IIdentityStore identityStore,
        ILoginThrottle throttle,
        PasswordHashService passwordHasher,
        IDataProtectionProvider dataProtection,
        TimeProvider clock)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out _))
            return Results.Unauthorized();

        var credential = await identityStore.FindCredentialByUserIdAsync(userId!, context.RequestAborted);
        if (credential is null) return Results.Unauthorized();

        var account = credential.NormalizedLoginIdentifier;
        var ip = context.Connection.RemoteIpAddress?.ToString();

        if (await throttle.RetryAfterAsync("login", account, ip, context.RequestAborted) is { } waitLogin)
        {
            context.Response.Headers.RetryAfter = ((int)Math.Ceiling(waitLogin.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return Results.Json(new { error = "too_many_attempts" }, statusCode: StatusCodes.Status429TooManyRequests);
        }

        if (await throttle.RetryAfterAsync("totp", account, ip, context.RequestAborted) is { } waitTotp)
        {
            context.Response.Headers.RetryAfter = ((int)Math.Ceiling(waitTotp.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return Results.Json(new { error = "too_many_attempts" }, statusCode: StatusCodes.Status429TooManyRequests);
        }

        if (string.IsNullOrWhiteSpace(request.CurrentPassword))
        {
            return Results.Json(new { error = "current_password_required" }, statusCode: StatusCodes.Status400BadRequest);
        }
        var passwordCheck = passwordHasher.Verify(userId!, credential.PasswordHash, request.CurrentPassword);
        if (passwordCheck == Microsoft.AspNetCore.Identity.PasswordVerificationResult.Failed)
        {
            await throttle.FailedAsync("login", account, ip, context.RequestAborted);
            return Results.Json(new { error = "current_password_incorrect" }, statusCode: StatusCodes.Status400BadRequest);
        }
        await throttle.SucceededAsync("login", account, ip, context.RequestAborted);

        var existingTotp = await identityStore.FindTotpCredentialAsync(userId!, context.RequestAborted);
        if (existingTotp is not null)
        {
            return Results.Json(new { error = "totp_already_enrolled" }, statusCode: StatusCodes.Status409Conflict);
        }

        var setupProtector = dataProtection.CreateProtector("BackupPlatform.Identity.TotpSetup.v1");
        string secretBase32;
        try
        {
            var unpacked = setupProtector.Unprotect(request.SetupToken);
            var parts = unpacked.Split('|');
            if (parts.Length != 3 || parts[0] != userId!.Value.ToString("D"))
                return Results.Json(new { error = "invalid_setup_token" }, statusCode: StatusCodes.Status400BadRequest);

            var expiresAtUnix = long.Parse(parts[2], CultureInfo.InvariantCulture);
            if (clock.GetUtcNow().ToUnixTimeSeconds() > expiresAtUnix)
                return Results.Json(new { error = "invalid_setup_token" }, statusCode: StatusCodes.Status400BadRequest);

            secretBase32 = parts[1];
        }
        catch
        {
            return Results.Json(new { error = "invalid_setup_token" }, statusCode: StatusCodes.Status400BadRequest);
        }

        var secretBytes = Totp.DecodeBase32(secretBase32);
        if (!Totp.VerifyCode(secretBytes, request.Code, clock.GetUtcNow(), null, out var matchedStep))
        {
            await throttle.FailedAsync("totp", account, ip, context.RequestAborted);
            return Results.Json(new { error = "invalid_verification_code" }, statusCode: StatusCodes.Status400BadRequest);
        }
        await throttle.SucceededAsync("totp", account, ip, context.RequestAborted);

        var protector = dataProtection.CreateProtector("BackupPlatform.Identity.Totp.v1");
        var encryptedSecret = protector.Protect(secretBase32);
        var now = clock.GetUtcNow();
        var totpCredential = new TotpCredential(userId!, encryptedSecret, now, matchedStep);
        var recoveryCodes = Totp.GenerateRecoveryCodes(10);
        var hashes = recoveryCodes.Select(code => Totp.HashRecoveryCode(userId!, code)).ToArray();
        var outcome = await identityStore.SaveTotpCredentialAsync(totpCredential, hashes, now, context.RequestAborted);
        if (outcome == TotpEnrollmentOutcome.Conflict)
        {
            return Results.Json(new { error = "totp_already_enrolled" }, statusCode: StatusCodes.Status409Conflict);
        }
        if (outcome == TotpEnrollmentOutcome.EnrolledWithoutRecoveryCodes)
        {
            recoveryCodes = [];
        }

        return Results.Ok(new RecoveryCodesResponse(recoveryCodes));
    }

    internal static async Task<IResult> RemoveTotpAsync(
        RemoveTotpRequest request,
        HttpContext context,
        IIdentityStore identityStore,
        ILoginThrottle throttle,
        PasswordHashService passwordHasher,
        IDataProtectionProvider dataProtection,
        TimeProvider clock)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out _))
            return Results.Unauthorized();

        var credential = await identityStore.FindCredentialByUserIdAsync(userId!, context.RequestAborted);
        if (credential is null) return Results.Unauthorized();

        var account = credential.NormalizedLoginIdentifier;
        var ip = context.Connection.RemoteIpAddress?.ToString();

        var verified = false;
        if (!string.IsNullOrWhiteSpace(request.CurrentPassword))
        {
            if (await throttle.RetryAfterAsync("login", account, ip, context.RequestAborted) is { } waitLogin)
            {
                context.Response.Headers.RetryAfter = ((int)Math.Ceiling(waitLogin.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                return Results.Json(new { error = "too_many_attempts" }, statusCode: StatusCodes.Status429TooManyRequests);
            }
            var passwordCheck = passwordHasher.Verify(userId!, credential.PasswordHash, request.CurrentPassword);
            if (passwordCheck != Microsoft.AspNetCore.Identity.PasswordVerificationResult.Failed)
            {
                verified = true;
                await throttle.SucceededAsync("login", account, ip, context.RequestAborted);
            }
            else
            {
                await throttle.FailedAsync("login", account, ip, context.RequestAborted);
            }
        }
        if (!verified && !string.IsNullOrWhiteSpace(request.Code))
        {
            if (await throttle.RetryAfterAsync("totp", account, ip, context.RequestAborted) is { } waitTotp)
            {
                context.Response.Headers.RetryAfter = ((int)Math.Ceiling(waitTotp.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                return Results.Json(new { error = "too_many_attempts" }, statusCode: StatusCodes.Status429TooManyRequests);
            }
            var totpCred = await identityStore.FindTotpCredentialAsync(userId!, context.RequestAborted);
            if (totpCred is not null)
            {
                var protector = dataProtection.CreateProtector("BackupPlatform.Identity.Totp.v1");
                var secretBase32 = protector.Unprotect(totpCred.EncryptedSecret);
                var secretBytes = Totp.DecodeBase32(secretBase32);
                if (Totp.VerifyCode(secretBytes, request.Code, clock.GetUtcNow(), totpCred.LastUsedEpochStep, out var matchedStep)
                    && await identityStore.TryUseTotpStepAsync(userId!, matchedStep, context.RequestAborted))
                {
                    verified = true;
                    await throttle.SucceededAsync("totp", account, ip, context.RequestAborted);
                }
                else
                {
                    await throttle.FailedAsync("totp", account, ip, context.RequestAborted);
                }
            }
            else
            {
                await throttle.FailedAsync("totp", account, ip, context.RequestAborted);
            }
        }

        if (!verified)
        {
            return Results.Json(new { error = "security_verification_failed" }, statusCode: StatusCodes.Status400BadRequest);
        }

        var now = clock.GetUtcNow();
        await identityStore.RemoveTotpCredentialAsync(userId!, now, context.RequestAborted);
        return Results.NoContent();
    }

    internal static async Task<IResult> RegenerateRecoveryCodesAsync(
        RegenerateRecoveryCodesRequest request,
        HttpContext context,
        IIdentityStore identityStore,
        ILoginThrottle throttle,
        PasswordHashService passwordHasher,
        IDataProtectionProvider dataProtection,
        TimeProvider clock)
    {
        if (!BrowserAuthentication.TryGetSession(context.User, out var userId, out _))
            return Results.Unauthorized();

        var credential = await identityStore.FindCredentialByUserIdAsync(userId!, context.RequestAborted);
        if (credential is null) return Results.Unauthorized();

        var account = credential.NormalizedLoginIdentifier;
        var ip = context.Connection.RemoteIpAddress?.ToString();

        var verified = false;
        if (!string.IsNullOrWhiteSpace(request.CurrentPassword))
        {
            if (await throttle.RetryAfterAsync("login", account, ip, context.RequestAborted) is { } waitLogin)
            {
                context.Response.Headers.RetryAfter = ((int)Math.Ceiling(waitLogin.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                return Results.Json(new { error = "too_many_attempts" }, statusCode: StatusCodes.Status429TooManyRequests);
            }
            var passwordCheck = passwordHasher.Verify(userId!, credential.PasswordHash, request.CurrentPassword);
            if (passwordCheck != Microsoft.AspNetCore.Identity.PasswordVerificationResult.Failed)
            {
                verified = true;
                await throttle.SucceededAsync("login", account, ip, context.RequestAborted);
            }
            else
            {
                await throttle.FailedAsync("login", account, ip, context.RequestAborted);
            }
        }
        if (!verified && !string.IsNullOrWhiteSpace(request.Code))
        {
            if (await throttle.RetryAfterAsync("totp", account, ip, context.RequestAborted) is { } waitTotp)
            {
                context.Response.Headers.RetryAfter = ((int)Math.Ceiling(waitTotp.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                return Results.Json(new { error = "too_many_attempts" }, statusCode: StatusCodes.Status429TooManyRequests);
            }
            var totpCred = await identityStore.FindTotpCredentialAsync(userId!, context.RequestAborted);
            if (totpCred is not null)
            {
                var protector = dataProtection.CreateProtector("BackupPlatform.Identity.Totp.v1");
                var secretBase32 = protector.Unprotect(totpCred.EncryptedSecret);
                var secretBytes = Totp.DecodeBase32(secretBase32);
                if (Totp.VerifyCode(secretBytes, request.Code, clock.GetUtcNow(), totpCred.LastUsedEpochStep, out var matchedStep)
                    && await identityStore.TryUseTotpStepAsync(userId!, matchedStep, context.RequestAborted))
                {
                    verified = true;
                    await throttle.SucceededAsync("totp", account, ip, context.RequestAborted);
                }
                else
                {
                    await throttle.FailedAsync("totp", account, ip, context.RequestAborted);
                }
            }
            else
            {
                await throttle.FailedAsync("totp", account, ip, context.RequestAborted);
            }
        }

        if (!verified)
        {
            return Results.Json(new { error = "security_verification_failed" }, statusCode: StatusCodes.Status400BadRequest);
        }

        var now = clock.GetUtcNow();
        var recoveryCodes = Totp.GenerateRecoveryCodes(10);
        var hashes = recoveryCodes.Select(code => Totp.HashRecoveryCode(userId!, code));
        await identityStore.SaveRecoveryCodesAsync(userId!, hashes, now, context.RequestAborted);

        return Results.Ok(new RecoveryCodesResponse(recoveryCodes));
    }
}
