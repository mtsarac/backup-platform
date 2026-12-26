using System.Diagnostics;
using System.Runtime.InteropServices;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Agent.Host;
using BackupPlatform.Agent.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

AgentMtlsPasswordFile.Install();
if (args.Length >= 2 && args[0] == "--exec-unprivileged")
{
    if (!OperatingSystem.IsWindows() && !ClearAmbientCapabilities()) Environment.ExitCode = 1;
    else
    {
        var childStart = new ProcessStartInfo(args[1]) { UseShellExecute = false };
        foreach (var argument in args.Skip(2)) childStart.ArgumentList.Add(argument);
        using var child = Process.Start(childStart) ?? throw new InvalidOperationException("The child process did not start.");
        await child.WaitForExitAsync().ConfigureAwait(false);
        Environment.ExitCode = child.ExitCode;
    }
    return;
}
if (await AgentUpdateCommands.TryRunAsync(args)) return;

if (args.FirstOrDefault() == "enroll")
{
    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, eventArgs) => { eventArgs.Cancel = true; cancellation.Cancel(); };
    Environment.ExitCode = await AgentEnrollmentCommand.RunAsync(args, cancellation.Token);
    return;
}

if (args.FirstOrDefault() == "certificate")
{
    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, eventArgs) => { eventArgs.Cancel = true; cancellation.Cancel(); };
    Environment.ExitCode = await AgentCertificateCommand.RunAsync(args, cancellation.Token);
    return;
}

#if AGENT_PLATFORM_WINDOWS
if (args.FirstOrDefault() == "--service-enroll")
{
    if (args.Length != 3) { Console.Error.WriteLine(AgentText.Get(AgentMessage.ServiceInstallerRequired)); Environment.ExitCode = 1; return; }
    var bootstrap = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
    bootstrap.Services.AddAgentPlatformHosting(bootstrap.Configuration["Agent:Instance"]);
    bootstrap.Services.AddSingleton<IHostedService>(provider =>
        new WindowsEnrollmentWorker(args[1], args[2], bootstrap.Configuration["Agent:Instance"], provider.GetRequiredService<IHostApplicationLifetime>()));
    using var serviceHost = bootstrap.Build();
    await serviceHost.RunAsync();
    return;
}
#endif

string? storeOverride = null;
if (args.Length == 2 && args[0] == "--store-directory")
{
    storeOverride = args[1];
    args = [];
}
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
builder.Logging.ClearProviders();
AgentUpdateCommands.ConfigureRuntime(builder.Configuration);
if (storeOverride is not null) { builder.Configuration["Agent:CredentialStoreDirectory"] = storeOverride; }
FileStream? identityLease = null;
try
{
    var directory = AgentCredentialStoreFactory.ResolveDirectory(builder.Configuration["Agent:CredentialStoreDirectory"]);
    identityLease = AgentEnrollmentLease.Acquire(directory);
    var identity = await AgentCredentialStoreFactory.Create(directory).LoadAsync(CancellationToken.None);
    if (identity is not null) { builder.Configuration["Agent:Backend:BaseUri"] = identity.ServerUri.AbsoluteUri; }
}
catch (Exception exception) when (exception is AgentEnrollmentException or AgentCredentialStoreException or ArgumentException or IOException or UnauthorizedAccessException)
{
    identityLease?.Dispose();
    Console.Error.WriteLine(AgentEnrollmentCommand.SafeError(exception));
    Environment.ExitCode = 1;
    return;
}
using var runtimeLease = identityLease;
builder.Services.AddAgentHost(builder.Configuration);
builder.Services.AddSingleton(_ => new AgentLogJournal(AgentCredentialStoreFactory.ResolveDirectory(builder.Configuration["Agent:CredentialStoreDirectory"]),
    builder.Configuration.GetValue<int?>("Agent:Logging:MaxPendingSegments") ?? AgentLogJournal.DefaultMaxPendingSegments));
builder.Services.AddSingleton<ILoggerProvider>(provider => provider.GetRequiredService<AgentLogJournal>());
builder.Services.AddSingleton<ILoggerProvider>(_ => new AgentUpdateDeferralLog(Console.Error));
builder.Services.AddHttpClient<AgentLogSender>(client => client.Timeout = TimeSpan.FromSeconds(30))
    .ConfigurePrimaryHttpMessageHandler(AgentMtlsTransport.CreateHandler)
    .SetHandlerLifetime(TimeSpan.FromMinutes(2));
builder.Services.AddHostedService(provider => provider.GetRequiredService<AgentLogSender>());
builder.Services.AddAgentPlatformHosting(builder.Configuration["Agent:Instance"]);
using var host = builder.Build();
await host.RunAsync();
[DllImport("libc", SetLastError = true)]
static extern int prctl(int option, ulong arg2, ulong arg3, ulong arg4, ulong arg5);

[DllImport("libc", SetLastError = true)]
static extern int capset(byte[] header, ulong[] data);

static bool ClearAmbientCapabilities()
{
    const int prCapAmbient = 47;
    const int prCapAmbientClearAll = 4;
    const uint linuxCapabilityVersion3 = 0x20080522;
    var header = BitConverter.GetBytes(linuxCapabilityVersion3).Concat(BitConverter.GetBytes(0)).ToArray();
    return capset(header, new ulong[6]) == 0 && prctl(prCapAmbient, prCapAmbientClearAll, 0, 0, 0) == 0;
}
