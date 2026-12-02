using System.Text;
using BackupPlatform.Agent.Host;

namespace BackupPlatform.AgentTests;

public sealed class AgentUpdateTrustTests
{
    [Fact]
    public void EmbeddedTrustIsUsedOnlyWhenNoOperatorKeysAreConfigured()
    {
        var configured = new Dictionary<string, string> { ["operator"] = "operator-key" };
        using var defaults = new MemoryStream(Encoding.UTF8.GetBytes("{\"release\":\"release-key\"}"));
        Assert.Same(configured, AgentUpdateCommands.ResolveTrustedKeys(configured, defaults));
        Assert.Equal(0, defaults.Position);
        var selected = AgentUpdateCommands.ResolveTrustedKeys([], defaults);
        Assert.Equal("release-key", selected["release"]);
        Assert.Empty(AgentUpdateCommands.ResolveTrustedKeys([], null));
    }
}
