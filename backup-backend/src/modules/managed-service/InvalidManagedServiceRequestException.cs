namespace BackupPlatform.ManagedService;

public sealed class InvalidManagedServiceRequestException(string field, string code)
    : Exception($"Invalid managed service request field '{field}' ({code}).")
{
    public string Field { get; } = field;
    public string Code { get; } = code;
}
