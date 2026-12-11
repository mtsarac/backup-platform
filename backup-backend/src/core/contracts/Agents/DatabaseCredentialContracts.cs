namespace BackupPlatform.Contracts.Agents;

public sealed record DatabaseLoginInput(string UserName, string Password)
{
    public override string ToString() => "DatabaseLoginInput { [redacted] }";
}

public sealed record DatabaseCredentialRequest
{
    public string Reference { get; init; } = string.Empty;
}

public sealed record DatabaseCredentialResponse
{
    public string UserName { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;

    public override string ToString() => "DatabaseCredentialResponse { [redacted] }";
}
