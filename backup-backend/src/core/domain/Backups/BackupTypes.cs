namespace BackupPlatform.Domain.Backups;

public static class BackupTypes
{
    public const string Full = "Full";
    public const string Differential = "Differential";
    public const string TransactionLog = "TransactionLog";

    public static bool IsKnown(string? value) => value is Full or Differential or TransactionLog;
}
