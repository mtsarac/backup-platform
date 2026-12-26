using BackupPlatform.Api.Security;
using Microsoft.Extensions.DependencyInjection;

namespace BackupPlatform.UnitTests.Agents;

public sealed class BootstrapCommandTests
{
    private static readonly string[] Variables =
    [
        "BACKUP_PLATFORM_BOOTSTRAP_LOGIN",
        "BACKUP_PLATFORM_BOOTSTRAP_DISPLAY_NAME",
        "BACKUP_PLATFORM_BOOTSTRAP_EMAIL",
        "BACKUP_PLATFORM_BOOTSTRAP_PASSWORD"
    ];

    [Fact]
    public async Task reports_every_missing_bootstrap_variable_on_one_line()
    {
        var original = Variables.Select(name => (Name: name, Value: Environment.GetEnvironmentVariable(name))).ToArray();
        try
        {
            foreach (var name in Variables) Environment.SetEnvironmentVariable(name, null);
            Environment.SetEnvironmentVariable(Variables[0], "admin");
            using var writer = new StringWriter();
            using var services = new ServiceCollection().BuildServiceProvider();

            var succeeded = await BootstrapCommand.ExecuteAsync(services, writer);

            Assert.False(succeeded);
            var line = Assert.Single(writer.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
            Assert.Contains("BACKUP_PLATFORM_BOOTSTRAP_DISPLAY_NAME", line);
            Assert.Contains("BACKUP_PLATFORM_BOOTSTRAP_EMAIL", line);
            Assert.Contains("BACKUP_PLATFORM_BOOTSTRAP_PASSWORD", line);
            Assert.DoesNotContain("BACKUP_PLATFORM_BOOTSTRAP_LOGIN", line);
        }
        finally
        {
            foreach (var item in original) Environment.SetEnvironmentVariable(item.Name, item.Value);
        }
    }

    [Fact]
    public async Task reports_all_four_variables_when_whitespace_counts_as_missing()
    {
        var original = Variables.Select(name => (Name: name, Value: Environment.GetEnvironmentVariable(name))).ToArray();
        try
        {
            foreach (var name in Variables) Environment.SetEnvironmentVariable(name, "   ");
            using var writer = new StringWriter();
            using var services = new ServiceCollection().BuildServiceProvider();

            var succeeded = await BootstrapCommand.ExecuteAsync(services, writer);

            Assert.False(succeeded);
            var line = Assert.Single(writer.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
            foreach (var name in Variables) Assert.Contains(name, line);
        }
        finally
        {
            foreach (var item in original) Environment.SetEnvironmentVariable(item.Name, item.Value);
        }
    }
}
