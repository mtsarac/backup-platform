using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Backups;

public sealed record BackupJobIdempotency(string Key, string Fingerprint);

public enum BackupJobCreateOutcome { Created, Replayed, Conflict, NotFound }

public sealed record BackupJobCreation(BackupJobCreateOutcome Outcome, BackupJobView? Job);

public interface IIdempotencyFingerprintKey
{
    ValueTask<byte[]> GetAsync(CancellationToken cancellationToken);
}

public static class BackupJobFingerprint
{
    public static BackupJobIdempotency Compute(byte[] key, TenantId tenantId, string idempotencyKey, CreateBackupJobRequest request)
    {
        var login = request.Configuration.DatabaseLogin;
        var canonical = JsonSerializer.Serialize(new
        {
            Name = request.Name?.Trim(), request.AgentId, Configuration = request.Configuration with { DatabaseLogin = null },
            Login = login is null ? null : new { UserName = login.UserName.Trim(), login.Password },
            request.RetryPolicy, request.OverlapPolicy, request.Schedule, request.Retention, request.Enabled
        });
        var input = Encoding.UTF8.GetBytes($"backup-job-request-v2:{tenantId.Value:N}:{idempotencyKey}:{canonical}");
        return new(idempotencyKey, Convert.ToHexStringLower(HMACSHA256.HashData(key, input)));
    }
}
