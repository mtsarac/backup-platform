using BackupPlatform.Domain.Storage;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.UnitTests.Storage;

public sealed class StorageProviderTypesTests
{
    [Theory]
    [InlineData("local", false, false, false)]
    [InlineData("central", false, false, false)]
    [InlineData("sftp", true, true, true)]
    [InlineData("google-drive", true, true, true)]
    [InlineData("s3", false, true, true)]
    [InlineData("smb", true, true, true)]
    [InlineData("ftp", true, true, true)]
    [InlineData("unknown", false, false, false)]
    public void CapabilityTableMatchesWhoExecutesAndWhoHoldsCredentialsOnBothSidesOfTheWire(string provider, bool agentExecuted, bool agentTransfer, bool external)
    {
        Assert.Equal(agentExecuted, StorageProviderTypes.AgentExecuted(provider));
        Assert.Equal(agentTransfer, StorageProviderTypes.AgentTransfer(provider));
        Assert.Equal(external, StorageProviderTypes.External(provider));
        Assert.Equal(agentExecuted, AgentStorageProviders.AgentExecuted(provider));
        Assert.Equal(agentTransfer, AgentStorageProviders.AgentTransfer(provider));
        Assert.Equal(external, AgentStorageProviders.External(provider));
    }
}
