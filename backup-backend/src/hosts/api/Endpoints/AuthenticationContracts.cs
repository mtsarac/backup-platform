using System.Text.Json.Serialization;

namespace BackupPlatform.Api.Endpoints;

public sealed record SessionResponse(
    bool Authenticated,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Restricted,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UserProfileResponse? User);

public sealed record AntiforgeryTokenResponse(string RequestToken, string HeaderName);

public sealed record LoginChallengeResponse(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? SecondFactorRequired = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? RequiresSecondFactor = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? PasswordChangeRequired = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? RequiresPasswordChange = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Methods = null);

public sealed record AccountSessionResponse(Guid Id, string Device, string IpAddress, DateTimeOffset LastActivityAt, bool IsCurrent);

public sealed record EmailRecoveryResponse(bool Available);

public sealed record SecurityStatusResponse(bool HasTotp, bool HasPasskeys, int RemainingRecoveryCodes, bool HasEmail, bool EmailVerified);

public sealed record TotpSetupResponse(string SetupToken, string ManualEntryKey, string QrUri, string QrSvg);

public sealed record RecoveryCodesResponse(IReadOnlyList<string> RecoveryCodes);

public sealed record PasskeyResponse(Guid Id, string Name, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt);

public sealed record PasskeyOptionsResponse(object Options, Guid ChallengeId);

public sealed record RegisteredPasskeyResponse(Guid Id, string Name, DateTimeOffset CreatedAt, IReadOnlyList<string> RecoveryCodes);

public sealed class LoginRequest
{
    public string LoginIdentifier { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
    public bool RememberMe { get; init; }
}

public sealed class TotpVerificationRequest
{
    public string Code { get; init; } = string.Empty;
}

public sealed class RecoveryCodeVerificationRequest
{
    public string RecoveryCode { get; init; } = string.Empty;
}

public sealed class EnrollTotpRequest
{
    public string SetupToken { get; init; } = string.Empty;
    public string Code { get; init; } = string.Empty;
    public string CurrentPassword { get; init; } = string.Empty;
}

public sealed class RemoveTotpRequest
{
    public string? CurrentPassword { get; init; }
    public string? Code { get; init; }
}

public sealed class RegenerateRecoveryCodesRequest
{
    public string? CurrentPassword { get; init; }
    public string? Code { get; init; }
}

public sealed class RegisterPasskeyRequest
{
    public Guid ChallengeId { get; init; }
    public string Name { get; init; } = string.Empty;
    public Fido2NetLib.AuthenticatorAttestationRawResponse Response { get; init; } = default!;
    public string? CurrentPassword { get; init; }
    public Guid? VerificationChallengeId { get; init; }
    public Fido2NetLib.AuthenticatorAssertionRawResponse? VerificationResponse { get; init; }
}

public sealed class RemovePasskeyRequest
{
    public string? CurrentPassword { get; init; }
    public Guid? VerificationChallengeId { get; init; }
    public Fido2NetLib.AuthenticatorAssertionRawResponse? VerificationResponse { get; init; }
}

public sealed class PasskeyLoginOptionsRequest
{
    public string? LoginIdentifier { get; init; }
}

public sealed class PasskeyLoginRequest
{
    public Guid ChallengeId { get; init; }
    public Fido2NetLib.AuthenticatorAssertionRawResponse Response { get; init; } = default!;
    public bool RememberMe { get; init; }
}

public sealed class SecondFactorVerifyRequest
{
    public Guid ChallengeId { get; init; }
    public Fido2NetLib.AuthenticatorAssertionRawResponse Response { get; init; } = default!;
}

public sealed record PasswordResetRequest(string? LoginIdentifier);

public sealed record PasswordResetCompletionRequest(string? Token, string? NewPassword);

public sealed record EmailVerificationConfirmationRequest(string? Token);

public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);
