using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Backups;

namespace BackupPlatform.Domain.Storage;

public sealed record StorageAreaEntry(
    Guid Id,
    string Name,
    string RootDirectory,
    string VolumeIdentity,
    long? ReservedFreeBytes,
    bool Enabled,
    bool MountCheckRequired,
    string? MountSource,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed class StorageArea
{
    public const int MaximumNameLength = 100;
    public const int MaximumRootLength = 1024;
    public const int MaximumVolumeIdentityLength = 256;
    public const int MaximumMountSourceLength = 512;

    private StorageArea()
    {
        Name = null!;
        NormalizedName = null!;
        RootDirectory = null!;
        VolumeIdentity = null!;
    }

    public StorageArea(
        Guid id, string name, string rootDirectory, string volumeIdentity, long? reservedFreeBytes,
        bool enabled, bool mountCheckRequired, string? mountSource, DateTimeOffset now)
    {
        BackupGuard.Id(id);
        var (display, normalized) = Names(name);
        if (reservedFreeBytes is < 0)
            throw new ArgumentOutOfRangeException(nameof(reservedFreeBytes));
        CheckMount(mountCheckRequired, mountSource);
        Id = id;
        Name = display;
        NormalizedName = normalized;
        RootDirectory = Root(rootDirectory);
        VolumeIdentity = Volume(volumeIdentity);
        ReservedFreeBytes = reservedFreeBytes;
        Enabled = enabled;
        MountCheckRequired = mountCheckRequired;
        MountSource = mountSource;
        CreatedAt = BackupGuard.Timestamp(now);
        UpdatedAt = CreatedAt;
    }

    public Guid Id { get; private set; }
    public string Name { get; private set; }
    public string NormalizedName { get; private set; }
    public string RootDirectory { get; private set; }
    public string VolumeIdentity { get; private set; }
    public long? ReservedFreeBytes { get; private set; }
    public bool Enabled { get; private set; }
    public bool MountCheckRequired { get; private set; }
    public string? MountSource { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static (string Display, string Normalized) Names(string? name)
    {
        var display = name?.Trim();
        if (string.IsNullOrEmpty(display) || display.Length > MaximumNameLength || display.Any(char.IsControl))
            throw new ArgumentException("Invalid storage area name.", nameof(name));
        return (display, NameKey.Of(display));
    }

    public void Rename(string? name)
    {
        var (display, normalized) = Names(name);
        Name = display;
        NormalizedName = normalized;
    }

    public void Reserve(long? reservedFreeBytes)
    {
        if (reservedFreeBytes is < 0)
            throw new ArgumentOutOfRangeException(nameof(reservedFreeBytes));
        ReservedFreeBytes = reservedFreeBytes;
    }

    public void Retarget(string rootDirectory, string volumeIdentity)
    {
        RootDirectory = Root(rootDirectory);
        VolumeIdentity = Volume(volumeIdentity);
    }

    public void SetEnabled(bool enabled) => Enabled = enabled;

    public void SetMountCheck(bool required, string? source)
    {
        CheckMount(required, source);
        MountCheckRequired = required;
        MountSource = source;
    }

    public void MarkUpdated(DateTimeOffset now) => UpdatedAt = BackupGuard.Timestamp(now);

    private static void CheckMount(bool required, string? source)
    {
        if (required && (string.IsNullOrWhiteSpace(source) || source.Length > MaximumMountSourceLength))
            throw new ArgumentException("A mount check needs an expected mount source.", nameof(source));
        if (!required && source is not null)
            throw new ArgumentException("A mount source needs a mount check.", nameof(source));
    }

    private static string Root(string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory) || !Path.IsPathFullyQualified(rootDirectory) || rootDirectory.Length > MaximumRootLength)
            throw new ArgumentException("Invalid storage area root directory.", nameof(rootDirectory));
        return Path.TrimEndingDirectorySeparator(rootDirectory);
    }

    private static string Volume(string volumeIdentity)
    {
        if (string.IsNullOrWhiteSpace(volumeIdentity) || volumeIdentity.Length > MaximumVolumeIdentityLength)
            throw new ArgumentException("Invalid storage area volume identity.", nameof(volumeIdentity));
        return volumeIdentity;
    }

    public StorageAreaEntry ToEntry() =>
        new(Id, Name, RootDirectory, VolumeIdentity, ReservedFreeBytes, Enabled, MountCheckRequired, MountSource, CreatedAt, UpdatedAt);
}
