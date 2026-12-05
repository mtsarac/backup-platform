using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Notifications;

namespace BackupPlatform.Application.Platform;

public interface IDemoRequestStore
{
    Task AddAsync(DemoRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<DemoRequest>> ListAsync(CancellationToken cancellationToken);
    Task<bool> GetEmailOptInAsync(UserId userId, CancellationToken cancellationToken);
    Task SetEmailOptInAsync(UserId userId, bool enabled, DateTimeOffset now, CancellationToken cancellationToken);
}
