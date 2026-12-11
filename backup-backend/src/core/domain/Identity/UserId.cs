namespace BackupPlatform.Domain.Identity;

public sealed record UserId
{
    public UserId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("An identity must not be empty.", nameof(value));
        }
        Value = value;
    }

    public Guid Value { get; }

    public static UserId New() => new(Guid.NewGuid());

    public static readonly UserId System = new(Guid.Parse("00000000-0000-0000-0000-000000000001"));
    public static readonly UserId Anonymous = new(Guid.Parse("00000000-0000-0000-0000-000000000002"));
    public override string ToString() => Value.ToString("D");
}
