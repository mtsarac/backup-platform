using System.Net.Mail;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Domain.Notifications;

public sealed class InvalidDemoRequestException(string field, string code) : Exception($"Invalid demo request field '{field}' ({code}).")
{
    public string Field { get; } = field;
    public string Code { get; } = code;
}

public sealed class DemoRequest
{
    public const int MaximumName = 100;
    public const int MaximumCompany = 150;
    public const int MaximumEmail = 254;
    public const int MaximumMessage = 2000;

    private DemoRequest()
    {
        Name = null!;
        Company = null!;
        Email = null!;
        Message = null!;
    }

    public DemoRequest(Guid id, string? name, string? company, string? email, string? message, DateTimeOffset createdAt)
    {
        if (id == Guid.Empty) throw new ArgumentException("Id must not be empty.", nameof(id));
        Id = id;
        Name = Required(name, "name", MaximumName);
        Company = Required(company, "company", MaximumCompany);
        Email = Required(email, "email", MaximumEmail);
        if (Email.Any(char.IsWhiteSpace) || !MailAddress.TryCreate(Email, out var address) || address.Address != Email || !address.Host.Contains('.'))
            throw new InvalidDemoRequestException("email", "invalid_value");
        Message = Required(message, "message", MaximumMessage);
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }
    public string Name { get; private set; }
    public string Company { get; private set; }
    public string Email { get; private set; }
    public string Message { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private static string Required(string? value, string field, int maximum)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed)) throw new InvalidDemoRequestException(field, "required");
        if (trimmed.Length > maximum) throw new InvalidDemoRequestException(field, "too_long");
        return trimmed;
    }
}

public sealed class DemoRequestEmailOptIn
{
    private DemoRequestEmailOptIn() { UserId = null!; }

    public DemoRequestEmailOptIn(UserId userId, DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(userId);
        UserId = userId;
        CreatedAt = createdAt;
    }

    public UserId UserId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
}
