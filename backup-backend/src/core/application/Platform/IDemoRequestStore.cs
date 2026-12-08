using BackupPlatform.Application.Lists;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Notifications;

namespace BackupPlatform.Application.Platform;

public interface IDemoRequestStore
{
    Task AddAsync(DemoRequest request, CancellationToken cancellationToken);
    Task<PagedResult<DemoRequest>> ListAsync(ListQuery query, CancellationToken cancellationToken);
    Task<bool> GetEmailOptInAsync(UserId userId, CancellationToken cancellationToken);
    Task SetEmailOptInAsync(UserId userId, bool enabled, DateTimeOffset now, CancellationToken cancellationToken);
}
