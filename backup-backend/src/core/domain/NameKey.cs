namespace BackupPlatform.Domain;

public static class NameKey
{
    public static string Of(string trimmedName) => trimmedName.Replace('İ', 'i').ToLowerInvariant();
}
