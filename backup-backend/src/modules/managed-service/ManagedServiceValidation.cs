using System.Text;
using System.Text.RegularExpressions;
using BackupPlatform.Domain;
using BackupPlatform.ManagedService.Plans;

namespace BackupPlatform.ManagedService;

public static partial class ManagedServiceValidation
{
    public const int MaximumPlanNameLength = 100;
    public const int MaximumQuotaPolicyReferenceLength = 64;

    public static (string Display, string Normalized) PlanName(string? value, string field = "name")
    {
        var builder = new StringBuilder();
        var pendingSpace = false;
        foreach (var character in value ?? string.Empty)
        {
            if (char.IsWhiteSpace(character))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }
            if (char.IsControl(character))
            {
                throw new InvalidManagedServiceRequestException(field, "invalid_characters");
            }
            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }
            builder.Append(character);
        }
        if (builder.Length == 0)
        {
            throw new InvalidManagedServiceRequestException(field, "required");
        }
        if (builder.Length > MaximumPlanNameLength)
        {
            throw new InvalidManagedServiceRequestException(field, "too_long");
        }
        var display = builder.ToString();
        return (display, NameKey.Of(display));
    }

    public static (string Display, string Normalized) PolicyName(string? value, string field = "name") => PlanName(value, field);

    public static string? QuotaPolicyReference(string? value, string field = "quotaPolicyReference")
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var trimmed = value.Trim();
        if (trimmed.Length > MaximumQuotaPolicyReferenceLength || !ReferencePattern().IsMatch(trimmed))
        {
            throw new InvalidManagedServiceRequestException(field, "invalid_value");
        }
        return trimmed;
    }

    public static long? PlanStorageLimit(long? bytes, string field = "storageLimit")
    {
        if (bytes is { } value && !StorageLimits.IsValid(value))
        {
            throw new InvalidManagedServiceRequestException(field, "out_of_range");
        }
        return bytes;
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex ReferencePattern();
}
