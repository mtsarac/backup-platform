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
#if AGENT_PLATFORM_WINDOWS
if (OperatingSystem.IsWindows()) BackupPlatform.BackupProviders.FileSystem.WindowsBackupAccess.SetEnabled(true);
#endif
if (args.Length >= 2 && args[0] == "--exec-unprivileged")
{
    if (OperatingSystem.IsWindows() || !ClearAmbientCapabilities())
    {
        Console.Error.WriteLine("The agent could not drop its backup read capability before starting the program.");
        Environment.ExitCode = 1;
        return;
    }
    RestoreDefaultSignals();
    var argv = new string[args.Length - 1];
    Array.Copy(args, 1, argv, 0, argv.Length);
    var envp = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
        .Select(entry => $"{entry.Key}={entry.Value}").ToArray();
    var pathPointer = Marshal.StringToCoTaskMemUTF8(argv[0]);
    Execvpe(pathPointer, ToPointerArray(argv), ToPointerArray(envp));
    var error = Marshal.GetLastPInvokeError();
    Console.Error.WriteLine(error == 2 ? "The program was not found." : error == 13 ? "Access to the program was denied." : "The program could not be started.");
    Environment.ExitCode = error == 2 ? 127 : error == 13 ? 126 : 1;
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

[DllImport("libc", EntryPoint = "execvpe", SetLastError = true)]
static extern int Execvpe(IntPtr pathname, IntPtr argv, IntPtr envp);

[DllImport("libc", EntryPoint = "sigemptyset", SetLastError = true)]
static extern int SigEmptySet(IntPtr set);

[DllImport("libc", EntryPoint = "sigprocmask", SetLastError = true)]
static extern int SigProcMask(int how, IntPtr set, IntPtr oldset);

[DllImport("libc", EntryPoint = "sigaction", SetLastError = true)]
static extern int SigAction(int signum, IntPtr act, IntPtr oldact);

static void RestoreDefaultSignals()
{
    var empty = Marshal.AllocHGlobal(128);
    var oldAction = Marshal.AllocHGlobal(256);
    var defaultAction = Marshal.AllocHGlobal(256);
    try
    {
        for (var offset = 0; offset < 256; offset++) Marshal.WriteByte(defaultAction, offset, 0);
        if (SigEmptySet(empty) == 0)
            SigProcMask(2, empty, IntPtr.Zero);
        for (var signalNumber = 1; signalNumber <= 64; signalNumber++)
        {
            if (signalNumber is 9 or 19) continue;
            if (signalNumber == 13 || (SigAction(signalNumber, IntPtr.Zero, oldAction) == 0 && Marshal.ReadIntPtr(oldAction) == (IntPtr)1))
                SigAction(signalNumber, defaultAction, IntPtr.Zero);
        }
    }
    finally
    {
        Marshal.FreeHGlobal(defaultAction);
        Marshal.FreeHGlobal(oldAction);
        Marshal.FreeHGlobal(empty);
    }
}

static IntPtr ToPointerArray(string[] values)
{
    var array = Marshal.AllocHGlobal(IntPtr.Size * (values.Length + 1));
    for (var index = 0; index < values.Length; index++)
        Marshal.WriteIntPtr(array, index * IntPtr.Size, Marshal.StringToCoTaskMemUTF8(values[index]));
    Marshal.WriteIntPtr(array, values.Length * IntPtr.Size, IntPtr.Zero);
    return array;
}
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
