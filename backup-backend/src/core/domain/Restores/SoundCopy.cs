using BackupPlatform.Domain.Backups;

namespace BackupPlatform.Domain.Restores;

public static class SoundCopy
{
    public static bool HasUsableState(in RestoreSource source, DateTimeOffset now) =>
        source.Status == BackupReplicaStatus.Available
        || source.Status == BackupReplicaStatus.DeletePending && source.DeleteAfter > now;

    public static bool IsVerified(in RestoreSource source) =>
        source.VerificationState == "Verified" && source.VerifiedAt is not null;

    public static bool HasMatchingChecksum(in RestoreSource source) =>
        source.ChecksumAlgorithm == "sha256" && source.ArtifactChecksumAlgorithm == "sha256"
        && source.ChecksumLength == 64 && source.Checksum == source.ArtifactChecksum
        && source.SizeBytes == source.ArtifactSizeBytes;

    public static bool IsSound(in RestoreSource source, DateTimeOffset now) =>
        HasUsableState(source, now) && IsVerified(source) && HasMatchingChecksum(source);

    public static bool IsSoundIgnoringGrace(in RestoreSource source) =>
        (source.Status is BackupReplicaStatus.Available or BackupReplicaStatus.DeletePending)
        && IsVerified(source) && HasMatchingChecksum(source);
}
