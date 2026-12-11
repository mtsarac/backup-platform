using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Identity;

public interface ICurrentUser
{
    bool IsAuthenticated { get; }
    UserId? UserId { get; }
}
