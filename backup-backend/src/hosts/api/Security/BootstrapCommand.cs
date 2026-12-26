using BackupPlatform.Api.Backups;
using BackupPlatform.Application.Backups;
using BackupPlatform.Infrastructure.Identity;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace BackupPlatform.Api.Security;

internal static class BootstrapCommand
{
    private const string LoginVariable = "BACKUP_PLATFORM_BOOTSTRAP_LOGIN";
    private const string DisplayNameVariable = "BACKUP_PLATFORM_BOOTSTRAP_DISPLAY_NAME";
    private const string EmailVariable = "BACKUP_PLATFORM_BOOTSTRAP_EMAIL";
    private const string PasswordVariable = "BACKUP_PLATFORM_BOOTSTRAP_PASSWORD";

    private static readonly string[] RequiredVariables = [LoginVariable, DisplayNameVariable, EmailVariable, PasswordVariable];

    public static async Task<bool> ExecuteAsync(IServiceProvider services, TextWriter? output = null)
    {
        var writer = output ?? Console.Out;
        var values = RequiredVariables.ToDictionary(name => name, name => Environment.GetEnvironmentVariable(name) ?? string.Empty);
        var missing = values.Where(pair => string.IsNullOrWhiteSpace(pair.Value)).Select(pair => pair.Key).ToArray();
        if (missing.Length > 0)
        {
            writer.WriteLine($"Set {string.Join(", ", missing)} externally for the explicit bootstrap command.");
            return false;
        }

        var configuration = services.GetRequiredService<IConfiguration>();
        var kitDirectory = configuration[ArtifactRecoveryConfiguration.KitDirectoryKey];
        if (!string.IsNullOrWhiteSpace(kitDirectory))
        {
            var recovery = services.GetRequiredService<ArtifactRecoveryOptions>();
            await PlatformRecoveryKit.EnsureAsync(kitDirectory, recovery, writer);
        }
        var issuerDirectory = configuration[AgentIssuerProvisioning.DirectoryKey];
        if (!string.IsNullOrWhiteSpace(issuerDirectory))
        {
            await AgentIssuerProvisioning.EnsureAsync(issuerDirectory, configuration["AgentSecurity:Mtls:IssuerPfxPath"], writer);
        }

        var options = services.GetRequiredService<DbContextOptions<PlatformDbContext>>();
        var userId = await UserBootstrapper.CreateInitialUserAsync(options, values[LoginVariable], values[DisplayNameVariable],
            values[EmailVariable], values[PasswordVariable], CancellationToken.None);
        writer.WriteLine($"Initial platform administrator created: {userId}.");
        return true;
    }
}
