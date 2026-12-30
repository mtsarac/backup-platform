using System.Text.Json;
using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Security;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Identity;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BackupPlatform.Api.Setup;

public sealed record SetupStatusResponse(bool Required);
public sealed record SetupStartResponse(Guid AttemptId, string File, string Code);

public sealed record SetupFinishRequest(Guid AttemptId, string? DisplayName = null, string? LoginIdentifier = null, string? Email = null, string? Password = null, bool Confirmed = false);

internal enum SetupFinishStatus { Completed, AlreadyCompleted, AttemptExpired, ConfirmationRequired, Invalid }

internal sealed record SetupFinishResult(SetupFinishStatus Status, string? Code = null, string? Field = null)
{
    public static readonly SetupFinishResult Completed = new(SetupFinishStatus.Completed);
    public static readonly SetupFinishResult AlreadyCompleted = new(SetupFinishStatus.AlreadyCompleted);
    public static readonly SetupFinishResult AttemptExpired = new(SetupFinishStatus.AttemptExpired);
    public static readonly SetupFinishResult ConfirmationRequired = new(SetupFinishStatus.ConfirmationRequired);
    public static SetupFinishResult Invalid(string field, string code) => new(SetupFinishStatus.Invalid, code, field);
}

public sealed class PlatformSetupService(DbContextOptions<PlatformDbContext> options, PlatformMasterKeyService masterKey, PasswordHashService hasher, TimeProvider time)
{
    private const int MaxOpenAttempts = 5;
    private const long SetupAdvisoryLockKey = 731429850126;
    private static readonly TimeSpan AttemptLifetime = TimeSpan.FromMinutes(15);
    private readonly object gate = new();
    private readonly List<Attempt> attempts = [];
    private sealed record Attempt(Guid Id, string PrivateKeyPem, string KeyId, DateTimeOffset ExpiresAt);

    public async Task<bool> IsRequiredAsync(CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return !await context.Users.AnyAsync(user => user.Role == UserRole.PlatformAdmin, cancellationToken);
    }

    public async Task<SetupStartResponse?> StartAsync(CancellationToken cancellationToken)
    {
        if (!await IsRequiredAsync(cancellationToken)) return null;
        var (privateKeyPem, handover) = masterKey.GenerateMasterKey();
        var now = time.GetUtcNow();
        var attempt = new Attempt(Guid.NewGuid(), privateKeyPem, handover.KeyId, now + AttemptLifetime);
        lock (gate)
        {
            attempts.RemoveAll(open => open.ExpiresAt <= now);
            while (attempts.Count >= MaxOpenAttempts) attempts.RemoveAt(0);
            attempts.Add(attempt);
        }
        return new SetupStartResponse(attempt.Id, handover.File, handover.Code);
    }

    internal async Task<SetupFinishResult> FinishAsync(SetupFinishRequest request, CancellationToken cancellationToken)
    {
        if (!await IsRequiredAsync(cancellationToken)) return SetupFinishResult.AlreadyCompleted;
        if (!request.Confirmed) return SetupFinishResult.ConfirmationRequired;
        if (string.IsNullOrWhiteSpace(request.DisplayName)) return SetupFinishResult.Invalid("displayName", "required");
        if (!LoginIdentifierNormalizer.TryNormalize(request.LoginIdentifier, out _)) return SetupFinishResult.Invalid("loginIdentifier", "invalid_value");
        try
        {
            LoginIdentifierNormalizer.NormalizeEmail(request.Email ?? string.Empty);
        }
        catch (ArgumentException)
        {
            return SetupFinishResult.Invalid("email", "invalid_value");
        }
        if (!PasswordPolicy.Validate(request.Password, out var passwordFailure)) return SetupFinishResult.Invalid("password", passwordFailure!);
        var now = time.GetUtcNow();
        Attempt? attempt;
        lock (gate)
        {
            attempts.RemoveAll(open => open.ExpiresAt <= now);
            attempt = attempts.SingleOrDefault(open => open.Id == request.AttemptId);
        }
        if (attempt is null) return await IsRequiredAsync(cancellationToken) ? SetupFinishResult.AttemptExpired : SetupFinishResult.AlreadyCompleted;
        var userId = UserId.New();
        var user = new User(userId, request.DisplayName!, UserRole.PlatformAdmin);
        var credential = new PasswordCredential(userId, request.LoginIdentifier!, hasher.Hash(userId, request.Password!), request.Email);
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlRawAsync($"SELECT pg_advisory_xact_lock({SetupAdvisoryLockKey})", cancellationToken);
        if (await context.Users.AnyAsync(existing => existing.Role == UserRole.PlatformAdmin, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            ClearAttempts();
            return SetupFinishResult.AlreadyCompleted;
        }
        context.Users.Add(user);
        context.PasswordCredentials.Add(credential);
        await masterKey.StoreSetupMasterKeyAsync(context, attempt.PrivateKeyPem, attempt.KeyId, now, cancellationToken);
        context.RecordAudit(AuditEvent.Record(now, UserId.System, AuditActorKind.System, AuditActions.UserSetupCompleted, null, "user", userId.Value.ToString("D")));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        ClearAttempts();
        return SetupFinishResult.Completed;
    }

    private void ClearAttempts()
    {
        lock (gate) attempts.Clear();
    }
}

public static class SetupEndpoints
{
    private const long MaximumBodyBytes = 16 * 1024;

    public static IEndpointRouteBuilder MapSetupEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var setup = endpoints.MapGroup("/api/setup").AllowAnonymous().WithTags("SetupEndpoints");
        setup.MapGet("/status", StatusAsync).RequireRateLimiting(AgentRateLimitOptions.Policies.SetupStatus).Produces<SetupStatusResponse>();
        setup.MapPost("/start", StartAsync).RequireRateLimiting(AgentRateLimitOptions.Policies.SetupStart).WithMetadata(new RequestSizeLimitAttribute(MaximumBodyBytes)).Produces<SetupStartResponse>();
        setup.MapPost("/finish", FinishAsync).RequireRateLimiting(AgentRateLimitOptions.Policies.SetupFinish);
        return endpoints;
    }

    private static async Task<IResult> StatusAsync(PlatformSetupService setup, CancellationToken cancellationToken) =>
        Results.Ok(new SetupStatusResponse(await setup.IsRequiredAsync(cancellationToken)));

    private static async Task<IResult> StartAsync(PlatformSetupService setup, CancellationToken cancellationToken) =>
        await setup.StartAsync(cancellationToken) is { } started ? Results.Ok(started) : Results.Conflict(new { error = "setup_already_completed" });

    private static async Task<IResult> FinishAsync(HttpRequest http, IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json, PlatformSetupService setup, CancellationToken cancellationToken)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await http.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaximumBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            buffer.Write(chunk, 0, read);
        }
        SetupFinishRequest? request;
        try { request = JsonSerializer.Deserialize<SetupFinishRequest>(buffer.ToArray(), json.Value.SerializerOptions); }
        catch (JsonException) { return InvalidBody(); }
        if (request is null) return InvalidBody();
        var result = await setup.FinishAsync(request, cancellationToken);
        return result.Status switch
        {
            SetupFinishStatus.Completed => Results.NoContent(),
            SetupFinishStatus.AlreadyCompleted => Results.Conflict(new { error = "setup_already_completed" }),
            SetupFinishStatus.AttemptExpired => Results.Json(new { error = "setup_attempt_expired" }, statusCode: StatusCodes.Status410Gone),
            SetupFinishStatus.ConfirmationRequired => Results.BadRequest(new { error = "confirmation_required" }),
            _ => Results.BadRequest(new { error = result.Code, field = result.Field })
        };
    }

    private static IResult InvalidBody() => Results.BadRequest(new { error = "invalid_request", field = "body" });
}
