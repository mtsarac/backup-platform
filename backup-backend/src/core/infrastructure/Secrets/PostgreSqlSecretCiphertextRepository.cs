using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.SecretProviders.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Secrets;

internal sealed class SecretCiphertextRecord
{
    public SecretCiphertextRecord()
    {
        Name = null!;
        Ciphertext = null!;
    }

    public string Name { get; set; }
    public string Ciphertext { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class PostgreSqlSecretCiphertextRepository(DbContextOptions<PlatformDbContext> options, TimeProvider time) : ISecretCiphertextRepository
{
    public async Task<bool> AnyAsync(CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.Set<SecretCiphertextRecord>().AsNoTracking().AnyAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.Set<SecretCiphertextRecord>().AsNoTracking().Where(record => record.Name.StartsWith(prefix))
            .Select(record => record.Name).ToListAsync(cancellationToken);
    }

    public async Task<string?> GetAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.Set<SecretCiphertextRecord>().AsNoTracking().Where(record => record.Name == name).Select(record => record.Ciphertext).SingleOrDefaultAsync(cancellationToken);
    }

    public async Task SetAsync(string name, string ciphertext, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(ciphertext);
        var now = time.GetUtcNow().ToUniversalTime();
        await using var context = PlatformOperationsDbContext.Create(options);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO platform_secrets ("Name", "Ciphertext", "CreatedAt", "UpdatedAt") VALUES ({name}, {ciphertext}, {now}, {now})
            ON CONFLICT ("Name") DO UPDATE SET "Ciphertext" = EXCLUDED."Ciphertext", "UpdatedAt" = EXCLUDED."UpdatedAt"
            """, cancellationToken);
    }

    public Task<bool> DestroyAsync(string name, CancellationToken cancellationToken) => DeleteAsync(name, cancellationToken);

    public async Task<bool> DeleteAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM platform_secrets WHERE \"Name\" = {name}", cancellationToken) > 0;
    }
}
