using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Identity;

public sealed class KnownSignIn(UserId userId, string deviceHash, string ipAddress, DateTimeOffset firstSeenAt)
{
    public UserId UserId { get; } = userId;
    public string DeviceHash { get; } = deviceHash;
    public string IpAddress { get; } = ipAddress;
    public DateTimeOffset FirstSeenAt { get; } = firstSeenAt.ToUniversalTime();
    public DateTimeOffset LastSeenAt { get; private set; } = firstSeenAt.ToUniversalTime();
}
