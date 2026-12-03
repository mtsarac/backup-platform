using BackupPlatform.Agent.Host;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.AgentTests;

public sealed class AgentUpdateDeferralLogTests
{
    [Fact]
    public void WritesTheUpdateDeferralWarningAndNothingElse()
    {
        var output = new StringWriter();
        using var provider = new AgentUpdateDeferralLog(output);
        provider.CreateLogger(typeof(AgentUpdateHostedService).FullName!).LogWarning("Agent update deferred ({Reason}).", "invalid_signature");
        provider.CreateLogger("BackupPlatform.Agent.Core.Backup.DatabaseBackupPipeline").LogWarning("password=hunter2");
        provider.CreateLogger(typeof(AgentUpdateHostedService).FullName!).LogInformation("chatty");
        var text = output.ToString();
        Assert.Contains("Agent update deferred (invalid_signature).", text);
        Assert.DoesNotContain("hunter2", text);
        Assert.DoesNotContain("chatty", text);
    }
}
