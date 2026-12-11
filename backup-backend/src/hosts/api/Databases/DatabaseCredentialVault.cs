using System.Text.Json;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.SecretProviders.Abstractions;

namespace BackupPlatform.Api.Databases;

public sealed class DatabaseLoginRejectedException() : ArgumentException("The database login is invalid or missing.");

public sealed class DatabaseCredentialVault(ISecretStore secrets, BackupPlatform.Application.Backups.IJobCredentialClaims claims, TimeProvider time)
{
    private const int MaxUserName = 128;
    private const int MaxPassword = 1024;

    public static bool BelongsTo(string? reference, Guid agentId) =>
        reference is { Length: 49 } && reference.StartsWith($"dbc-{agentId:N}-", StringComparison.Ordinal) && reference[37..].All(char.IsAsciiHexDigitLower);

    public async Task<string> StoreAsync(Guid agentId, DatabaseLoginInput login, CancellationToken cancellationToken, string? referenceSeed = null)
    {
        if (string.IsNullOrWhiteSpace(login.UserName) || login.UserName.Length > MaxUserName || login.UserName.Any(char.IsControl)
            || string.IsNullOrEmpty(login.Password) || login.Password.Length > MaxPassword)
            throw new DatabaseLoginRejectedException();
        var reference = referenceSeed is null ? NewReference(agentId) : SeededReference(agentId, referenceSeed);
        if (referenceSeed is not null) await claims.ClaimAsync(reference, time.GetUtcNow(), cancellationToken);
        var payload = JsonSerializer.Serialize(new DatabaseCredentialResponse { UserName = login.UserName.Trim(), Password = login.Password });
        await secrets.SetAsync(new SecretReference(reference), new SecretValue(payload), cancellationToken);
        return reference;
    }

    public bool AcceptsTarget(Guid agentId, BackupPlatform.Application.Restores.RestoreTargetRequest? target) =>
        target is null || target.IntegratedSecurity || BelongsTo(target.DatabaseCredentialReference, agentId);

    public async Task<string?> PrepareAsync(Guid agentId, bool integratedSecurity, DatabaseLoginInput? login, string? requested, CancellationToken cancellationToken, string? referenceSeed = null)
    {
        if (integratedSecurity) return null;
        if (login is not null) return await StoreAsync(agentId, login, cancellationToken, referenceSeed);
        return BelongsTo(requested, agentId) ? requested : throw new DatabaseLoginRejectedException();
    }

    public async Task<DatabaseCredentialResponse?> ResolveAsync(Guid agentId, string? reference, CancellationToken cancellationToken)
    {
        if (!BelongsTo(reference, agentId)) return null;
        try
        {
            var value = await secrets.ResolveAsync(new SecretReference(reference!), cancellationToken);
            return JsonSerializer.Deserialize<DatabaseCredentialResponse>(value.Reveal());
        }
        catch (Exception exception) when (exception is SecretUnavailableException or JsonException)
        {
            return null;
        }
    }

    private static string SeededReference(Guid agentId, string seed) =>
        $"dbc-{agentId:N}-{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("job-login-ref-v1:" + seed)))[..12]}";

    public async Task<bool> DeleteAsync(string reference, CancellationToken cancellationToken)
    {
        var existed = await secrets.DeleteAsync(new SecretReference(reference), cancellationToken);
        await claims.ReleaseAsync(reference, cancellationToken);
        return existed;
    }

    public async Task DeleteReplacedAsync(string reference, CancellationToken cancellationToken)
    {
        if (await claims.IsReferencedAsync(reference, cancellationToken)) return;
        await claims.ClaimAsync(reference, time.GetUtcNow(), cancellationToken);
        try { await DeleteAsync(reference, cancellationToken); }
        catch (SecretUnavailableException) { }
    }

    public Task DeleteStoredAsync(string reference, CancellationToken cancellationToken) => secrets.DeleteAsync(new SecretReference(reference), cancellationToken);

    private static string NewReference(Guid agentId) => $"dbc-{agentId:N}-{Guid.NewGuid().ToString("N")[..12]}";
}
