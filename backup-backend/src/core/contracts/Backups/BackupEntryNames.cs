namespace BackupPlatform.Contracts.Backups;

public static class BackupEntryNames
{
    public static bool IsValid(string path)
    {
        if (string.IsNullOrEmpty(path) || path.StartsWith('/') || path.Split('/').Any(segment => segment is "" or "." or ".."))
            return false;
        for (var index = 0; index < path.Length; index++)
        {
            var character = path[index];
            if (char.IsControl(character)) return false;
            if (character is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069') return false;
            if (char.IsHighSurrogate(character) && index + 1 < path.Length && char.IsLowSurrogate(path[index + 1])) { index++; continue; }
            if (char.IsSurrogate(character)) return false;
        }
        return true;
    }
}
