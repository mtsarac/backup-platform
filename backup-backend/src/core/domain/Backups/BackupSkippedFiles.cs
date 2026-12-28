namespace BackupPlatform.Domain.Backups;

public sealed record BackupSkippedFileEntry(string Path, string Reason);

public sealed record BackupSkippedFiles(int Count, IReadOnlyList<BackupSkippedFileEntry> Items);
