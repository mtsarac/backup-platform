namespace BackupPlatform.Identity;

public static class PasswordPolicy
{
    public const int MinimumLength = 8;
    public const int MaximumLength = 1024;

    private static readonly Lazy<HashSet<string>> BlockedPasswords = new(() =>
    {
        using var stream = typeof(PasswordPolicy).Assembly.GetManifestResourceStream("BackupPlatform.Identity.common-passwords.txt")
            ?? throw new InvalidOperationException("The common password list is missing.");
        using var reader = new StreamReader(stream);
        var passwords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.ReadLine() is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line)) passwords.Add(line.Trim());
        }

        return passwords;
    });

    public static bool Validate(string? password, out string? failureReason)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            failureReason = "password_required";
            return false;
        }

        var trimmed = password.Trim();

        if (trimmed.Length < MinimumLength)
        {
            failureReason = "password_too_short";
            return false;
        }

        if (password.Length > MaximumLength)
        {
            failureReason = "password_too_long";
            return false;
        }

        if (BlockedPasswords.Value.Contains(trimmed))
        {
            failureReason = "password_common_or_breached";
            return false;
        }

        failureReason = null;
        return true;
    }

    public static void ThrowIfInvalid(string? password)
    {
        if (!Validate(password, out var reason))
        {
            throw new ArgumentException(reason switch
            {
                "password_too_short" => "A password must be at least 8 characters long.",
                "password_too_long" => "A password must not exceed 1024 characters.",
                "password_common_or_breached" => "This password is too common or known to be breached. Choose a different password.",
                _ => "A valid password is required."
            }, nameof(password));
        }
    }
}
