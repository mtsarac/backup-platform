using System.Security.Cryptography;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Encryption;
using BackupPlatform.Infrastructure.Notifications;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.SecretProviders.DataProtection;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Api.Backups;

public sealed record RecoveryFileHandover(string File, string Code, string KeyId);

public sealed class PlatformMasterKeyService(ISecretStore secrets, IDataProtectionProvider protection, DbContextOptions<PlatformDbContext> options, TimeProvider time, ILogger<PlatformMasterKeyService> logger) : IPlatformRecoveryKeyProvider
{
    public static readonly SecretReference Secret = new("platform-master-key");
    private const int KeyVersion = 1;
    private const int KeyBits = 4096;

    public async Task<PlatformRecoveryKey?> GetAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!await secrets.ExistsAsync(Secret, cancellationToken)) return null;
            var privateKeyPem = (await secrets.ResolveAsync(Secret, cancellationToken)).Reveal();
            using var rsa = ReadKey(privateKeyPem);
            var spki = rsa.ExportSubjectPublicKeyInfo();
            return new PlatformRecoveryKey(KeyVersion, BpeKeyId.FromSpki(spki), spki);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError("platform_recovery_unavailable: the stored platform master key cannot be read ({ExceptionType}).", exception.GetType().Name);
            throw new SecretUnavailableException();
        }
    }

    public (string PrivateKeyPem, RecoveryFileHandover Handover) GenerateMasterKey()
    {
        using var generated = RSA.Create(KeyBits);
        var privateKeyPem = generated.ExportPkcs8PrivateKeyPem();
        var keyId = BpeKeyId.FromSpki(generated.ExportSubjectPublicKeyInfo());
        var code = RecoveryFile.GenerateCode();
        return (privateKeyPem, new RecoveryFileHandover(RecoveryFile.Encrypt(generated, code), code, keyId));
    }

    public async Task StoreSetupMasterKeyAsync(PlatformOperationsDbContext context, string privateKeyPem, string keyId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO platform_secrets ("Name", "Ciphertext", "CreatedAt", "UpdatedAt")
            VALUES ({Secret.Name}, {DataProtectionSecretStore.ProtectValue(protection, Secret, privateKeyPem)}, {now}, {now})
            """, cancellationToken);
        context.RecordAudit(AuditEvent.Record(now, UserId.System, AuditActorKind.System, AuditActions.PlatformMasterKeyCreated, null, "platform_master_key", "platform",
            new Dictionary<string, object?> { ["result"] = "created", ["keyId"] = keyId }));
    }

    public async Task<RecoveryFileHandover> IssueAsync(UserId actor, CancellationToken cancellationToken)
    {
        var privateKeyPem = (await secrets.ResolveAsync(Secret, cancellationToken)).Reveal();
        using var rsa = ReadKey(privateKeyPem);
        var keyId = BpeKeyId.FromSpki(rsa.ExportSubjectPublicKeyInfo());
        var code = RecoveryFile.GenerateCode();
        var file = RecoveryFile.Encrypt(rsa, code);
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var now = time.GetUtcNow();
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, AuditActions.PlatformRecoveryFileRenewed, null, "platform_master_key", "platform",
            new Dictionary<string, object?> { ["result"] = "renewed", ["keyId"] = keyId }));
        await SecurityNotifications.RecordAsync(context, actor, NotificationEventTypes.SecurityRecoveryFileRenewed, now, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new RecoveryFileHandover(file, code, keyId);
    }

    private static RSA ReadKey(string privateKeyPem)
    {
        var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(privateKeyPem);
            return rsa;
        }
        catch (Exception exception) when (exception is ArgumentException or CryptographicException)
        {
            rsa.Dispose();
            throw new SecretUnavailableException();
        }
    }
}
