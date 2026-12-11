using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Agents.Enrollment;

public sealed class PlatformAgentSettings
{
    public const int SingletonId = 1;
    public const int MaximumServerUrlLength = 2048;

    private PlatformAgentSettings()
    {
        UpdatedBy = null!;
    }

    public PlatformAgentSettings(string? serverUrl, int enrollmentTokenLifetimeMinutes, UserId updatedBy, DateTimeOffset updatedAt)
    {
        ArgumentNullException.ThrowIfNull(updatedBy);
        ServerUrl = serverUrl;
        EnrollmentTokenLifetimeMinutes = enrollmentTokenLifetimeMinutes;
        UpdatedBy = updatedBy;
        UpdatedAt = updatedAt.ToUniversalTime();
    }

    public int Id { get; private set; } = SingletonId;
    public string? ServerUrl { get; private set; }
    public int EnrollmentTokenLifetimeMinutes { get; private set; }
    public UserId UpdatedBy { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public bool Set(string? serverUrl, int enrollmentTokenLifetimeMinutes, UserId updatedBy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(updatedBy);
        if (ServerUrl == serverUrl && EnrollmentTokenLifetimeMinutes == enrollmentTokenLifetimeMinutes)
        {
            return false;
        }
        ServerUrl = serverUrl;
        EnrollmentTokenLifetimeMinutes = enrollmentTokenLifetimeMinutes;
        UpdatedBy = updatedBy;
        UpdatedAt = now.ToUniversalTime();
        return true;
    }
}

public sealed record PlatformAgentSettingsState(string? ServerUrl, int EnrollmentTokenLifetimeMinutes, DateTimeOffset UpdatedAt);

public interface IPlatformAgentSettingsStore
{
    Task<PlatformAgentSettingsState?> GetAsync(CancellationToken cancellationToken);

    Task SaveAsync(string? serverUrl, int enrollmentTokenLifetimeMinutes, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);

    Task RecordUpdatePublishedAsync(UserId actor, string platform, string version, string packageSha256, long packageSize, string keyId, DateTimeOffset now, CancellationToken cancellationToken);
    Task RecordUpdateRetirementAsync(UserId actor, string platform, string version, bool retired, DateTimeOffset now, CancellationToken cancellationToken);
}
