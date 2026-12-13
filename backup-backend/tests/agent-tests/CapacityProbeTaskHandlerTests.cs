using BackupPlatform.Agent.Core.Storage;
using BackupPlatform.Contracts.Storage;

namespace BackupPlatform.AgentTests;

public sealed class CapacityProbeTaskHandlerTests
{
    [Fact]
    public async Task A_local_probe_measures_an_absolute_path_without_a_configured_volume()
    {
        var directory = Directory.CreateTempSubdirectory("bp-capacity-");
        try
        {
            var result = await new CapacityProbeTaskHandler(localTargetAllowed: path => path == directory.FullName).ExecuteAsync(new CapacityProbeTaskRequest
            {
                TaskId = Guid.NewGuid(), ConnectionId = Guid.NewGuid(), ProviderType = "local",
                Configuration = new Dictionary<string, string> { ["volume"] = directory.FullName }
            });
            Assert.True(result.Succeeded);
            Assert.NotNull(result.FreeBytes);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task A_path_outside_the_allowed_roots_is_invalid()
    {
        var directory = Directory.CreateTempSubdirectory("bp-capacity-");
        try
        {
            var result = await new CapacityProbeTaskHandler(localTargetAllowed: _ => false).ExecuteAsync(new CapacityProbeTaskRequest
            {
                TaskId = Guid.NewGuid(), ConnectionId = Guid.NewGuid(), ProviderType = "local",
                Configuration = new Dictionary<string, string> { ["volume"] = directory.FullName }
            });
            Assert.False(result.Succeeded);
            Assert.Equal(CapacityProbeFailureCodes.InvalidConfiguration, result.ErrorCode);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task A_relative_target_is_invalid()
    {
        var result = await new CapacityProbeTaskHandler().ExecuteAsync(new CapacityProbeTaskRequest
        {
            TaskId = Guid.NewGuid(), ConnectionId = Guid.NewGuid(), ProviderType = "local",
            Configuration = new Dictionary<string, string> { ["volume"] = "relative-disk" }
        });
        Assert.False(result.Succeeded);
        Assert.Equal(CapacityProbeFailureCodes.InvalidConfiguration, result.ErrorCode);
    }
}
