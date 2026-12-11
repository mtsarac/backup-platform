namespace BackupPlatform.Contracts.Protocol;

public sealed record ProtocolNegotiationContract
{
    public ProtocolNegotiationContract(ProtocolVersion version, ProtocolVersionRange supportedVersions)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(supportedVersions);
        if (!supportedVersions.Contains(version))
        {
            throw new ArgumentException("The advertised protocol version must be in its supported window.", nameof(version));
        }
        Version = version;
        SupportedVersions = supportedVersions;
    }

    public ProtocolVersion Version { get; }

    public ProtocolVersionRange SupportedVersions { get; }
}
