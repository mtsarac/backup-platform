using BackupPlatform.Api.Backups;
using BackupPlatform.Application.Backups;
using BackupPlatform.Infrastructure.Identity;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace BackupPlatform.Api.Security;

/// <summary>One-time CLI provisioning using externally supplied credentials; never exposed over HTTP.</summary>
internal static class BootstrapCommand
{
    public static async Task ExecuteAsync(IServiceProvider services)
    {
        var login = RequireEnvironment("BACKUP_PLATFORM_BOOTSTRAP_LOGIN");
        var displayName = RequireEnvironment("BACKUP_PLATFORM_BOOTSTRAP_DISPLAY_NAME");
        var email = RequireEnvironment("BACKUP_PLATFORM_BOOTSTRAP_EMAIL");
        var password = RequireEnvironment("BACKUP_PLATFORM_BOOTSTRAP_PASSWORD");
        var configuration = services.GetRequiredService<IConfiguration>();
        var kitDirectory = configuration[ArtifactRecoveryConfiguration.KitDirectoryKey];
        if (!string.IsNullOrWhiteSpace(kitDirectory))
        {
            var recovery = services.GetRequiredService<ArtifactRecoveryOptions>();
            await PlatformRecoveryKit.EnsureAsync(kitDirectory, recovery, Console.Out);
        }
        var issuerDirectory = configuration[AgentIssuerProvisioning.DirectoryKey];
        if (!string.IsNullOrWhiteSpace(issuerDirectory))
        {
            await AgentIssuerProvisioning.EnsureAsync(issuerDirectory, configuration["AgentSecurity:Mtls:IssuerPfxPath"], Console.Out);
        }

        var options = services.GetRequiredService<DbContextOptions<PlatformDbContext>>();
        var userId = await UserBootstrapper.CreateInitialUserAsync(options, login, displayName, email, password, CancellationToken.None);
        Console.WriteLine($"Initial platform administrator created: {userId}.");
    }

    private static string RequireEnvironment(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"Set {name} externally for the explicit bootstrap command.");
        }
        return value;
    }
}
