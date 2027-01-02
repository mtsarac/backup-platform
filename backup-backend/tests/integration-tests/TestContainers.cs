using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using Npgsql;
using Renci.SshNet;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

namespace BackupPlatform.IntegrationTests;

internal static class TestContainers
{
    private const string PostgresImage = "postgres:18-alpine";
    private const string MsSqlImage = "mcr.microsoft.com/mssql/server:2025-CU11-GDR1-ubuntu-24.04";
    private const string SftpImage = "atmoz/sftp:alpine";
    private const string SmbImage = "dockurr/samba:4.25.4";
    private const string FtpImage = "fauria/vsftpd@sha256:6d71d7c7f1b0ab2844ec7dc7999a30aef6d758b6d8179cf5967513f87c79c177";
    private const string S3Image = "chrislusf/seaweedfs:4.59";
    private const string S3AccessKey = "minioadmin";
    private const string S3SecretKey = "minioadmin";
    private const string SftpUser = "testuser";
    private const string SftpPassword = "testpass";
    private const string SmbUser = "smbtest";
    private const string SmbPassword = "smbtestpass";
    private const string FtpUser = "ftptest";
    private const string FtpPassword = "ftptestpass";

    private static readonly DotNet.Testcontainers.Networks.INetwork Network = new NetworkBuilder().WithName($"bp-integration-{Guid.NewGuid():N}").Build();

    public static readonly DotNet.Testcontainers.Networks.INetwork ZonedNetwork = new NetworkBuilder().WithName($"bp-zoned-{Guid.NewGuid():N}").Build();

    private static readonly Lazy<PostgreSqlContainer> Postgres = new(StartPostgres);
    private static readonly Lazy<MsSqlServer> MsSql = new(() => StartMsSql(CreateMsSqlStagingDirectory()));
    private static readonly Lazy<MsSqlServer> MsSqlSecond = new(() => StartMsSql(MsSql.Value.StagingAgentDirectory));
    private static readonly Lazy<MsSqlServer> AgentHostSql = new(CreateAgentHostStaging);
    private static readonly Lazy<string> ZonedStagingDirectory = new(CreateMsSqlStagingDirectory);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<MsSqlServer>> ZonedSql = new(StringComparer.Ordinal);
    private static readonly Lazy<SftpServer> Sftp = new(StartSftp);
    private static readonly Lazy<SmbServer> Smb = new(StartSmb);
    private static readonly Lazy<SftpServer> SftpHome = new(StartSftpWithHome);
    private static readonly Lazy<S3TargetServer> S3 = new(StartS3);

    public static string PostgresAdministrativeConnectionString =>
        new NpgsqlConnectionStringBuilder(Postgres.Value.GetConnectionString()) { SslMode = SslMode.Disable }.ConnectionString;

    public static MsSqlServer MsSqlServer => MsSql.Value;

    public static MsSqlServer MsSqlRestoreTarget => MsSqlSecond.Value;

    public static MsSqlServer AgentHostMsSqlServer => AgentHostSql.Value;
    public static SftpServer SftpHomeServer => SftpHome.Value;

    public static MsSqlServer AgentHostMsSqlServerInZone(string zone) =>
        ZonedSql.GetOrAdd(zone, key => new Lazy<MsSqlServer>(() => InAgentHostDirectory(StartMsSql(ZonedStagingDirectory.Value, key, ZonedNetwork)))).Value;

    public static SftpServer SftpServer => Sftp.Value;
    public static SmbServer SmbServer => Smb.Value;
    public static S3TargetServer S3TargetServer => S3.Value;

    private static T Start<T>(Func<T> create) where T : IContainer => ContainerStartup.StartWithRetry(create, container => container.StartAsync());

    private static PostgreSqlContainer StartPostgres() => Start(() => new PostgreSqlBuilder(PostgresImage)
        .WithNetwork(Network)
        .WithResourceMapping(System.Text.Encoding.UTF8.GetBytes(
            "#!/bin/sh\n" +
            "printf '\\nhost replication all samenet scram-sha-256\\n' >> \"$PGDATA/pg_hba.conf\"\n" +
            "printf '\\nmax_connections = 500\\nfsync = off\\nsynchronous_commit = off\\nfull_page_writes = off\\nwal_keep_size = 2GB\\n' >> \"$PGDATA/postgresql.conf\"\n"),
            DotNet.Testcontainers.Builders.FilePath.Of("/docker-entrypoint-initdb.d/init-config.sh"))
        .Build());

    [System.Runtime.InteropServices.DllImport("libc")]
    private static extern uint getgid();

    internal static string CreateMsSqlStagingDirectory()
    {
        var staging = Directory.CreateTempSubdirectory("bp_it_mssql_staging_");
        MakeStagingDirectoryShared(staging.FullName);
        return staging.FullName;
    }

    private static void MakeStagingDirectoryShared(string directory)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(directory, UnixFileMode.SetGroup | UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);
        }
    }

    private static MsSqlServer CreateAgentHostStaging() => InAgentHostDirectory(MsSql.Value);

    private static MsSqlServer InAgentHostDirectory(MsSqlServer server)
    {
        var agentDirectory = Directory.CreateDirectory(Path.Combine(server.StagingAgentDirectory, "agent-host")).FullName;
        MakeStagingDirectoryShared(agentDirectory);
        return server with { StagingServerDirectory = server.StagingServerDirectory + "/agent-host", StagingAgentDirectory = agentDirectory };
    }

    private static MsSqlServer StartMsSql(string stagingDirectory) => StartMsSql(stagingDirectory, "UTC", Network);

    private static MsSqlServer StartMsSql(string stagingDirectory, string zone, DotNet.Testcontainers.Networks.INetwork network)
    {
        const string serverStaging = "/var/opt/mssql/staging";
        var builder = MsSqlWithStaging(stagingDirectory, serverStaging, network).WithEnvironment("TZ", zone);

        var container = StartMsSqlAsync(builder).GetAwaiter().GetResult();
        return new MsSqlServer(container.Hostname, container.GetMappedPublicPort(1433), MsSqlBuilder.DefaultUsername, MsSqlBuilder.DefaultPassword, serverStaging, stagingDirectory);
    }

    internal static Task<MsSqlContainer> StartMsSqlAsync(MsSqlBuilder builder) =>
        ContainerStartup.StartSqlServerAsync(builder.Build, container => container.StartAsync(), Console.Error.WriteLine);

    internal static MsSqlBuilder MsSqlWithStaging(string stagingDirectory, string serverStaging, DotNet.Testcontainers.Networks.INetwork network, string? user = null)
    {
        var builder = new MsSqlBuilder(MsSqlImage).WithNetwork(network).WithBindMount(stagingDirectory, serverStaging);
        if (!OperatingSystem.IsLinux()) return builder;
        return builder.WithCreateParameterModifier(parameters =>
        {
            if (user is not null) parameters.User = user;
            (parameters.HostConfig ??= new()).GroupAdd = [getgid().ToString(System.Globalization.CultureInfo.InvariantCulture)];
        });
    }

    private static SftpServer StartSftp()
    {
        var container = Start(() => new ContainerBuilder(SftpImage)
            .WithNetwork(Network)
            .WithPortBinding(22, assignRandomHostPort: true)
            .WithCommand($"{SftpUser}:{SftpPassword}:::upload")
            .WithResourceMapping(System.Text.Encoding.UTF8.GetBytes("#!/bin/sh\necho 'PerSourcePenalties no' >> /etc/ssh/sshd_config\ncat >> /etc/ssh/sshd_config <<CONF\nMatch User testuser\n  ForceCommand internal-sftp -d /upload\nCONF\n"), FilePath.Of("/etc/sftp.d/20-chroot-home.sh"),
                fileMode: UnixFileModes.UserRead | UnixFileModes.UserWrite | UnixFileModes.UserExecute | UnixFileModes.GroupRead | UnixFileModes.OtherRead)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Server listening on"))
            .Build());
        var port = container.GetMappedPublicPort(22);
        return new SftpServer(container.Hostname, port, SftpUser, SftpPassword, HostKeyFingerprint(container.Hostname, port), "/upload");
    }
    private static SftpServer StartSftpWithHome()
    {
        var container = Start(() => new ContainerBuilder(SftpImage)
            .WithNetwork(Network)
            .WithPortBinding(22, assignRandomHostPort: true)
            .WithCommand("testuser:testpass:::upload", "homeuser:homepass:::upload")
            .WithResourceMapping(System.Text.Encoding.UTF8.GetBytes(
                "#!/bin/sh\nchown homeuser:users /home/homeuser\ncat >> /etc/ssh/sshd_config <<CONF\nMatch User homeuser\n  ChrootDirectory none\nMatch all\n  ChrootDirectory %h\nCONF\n"),
                FilePath.Of("/etc/sftp.d/10-homeuser.sh"),
                fileMode: UnixFileModes.UserRead | UnixFileModes.UserWrite | UnixFileModes.UserExecute | UnixFileModes.GroupRead | UnixFileModes.OtherRead)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Server listening on"))
            .Build());
        var port = container.GetMappedPublicPort(22);
        return new SftpServer(container.Hostname, port, "homeuser", "homepass", HostKeyFingerprint(container.Hostname, port, "homeuser", "homepass"), "/home/homeuser/upload");
    }

    internal static IContainer StartSmbContainer(bool requireSigning = true, string? maxProtocol = null) => Start(() =>
    {
        var protocol = maxProtocol is null ? string.Empty : $"server max protocol = {maxProtocol}";
        var config = $$"""
            [global]
               workgroup = WORKGROUP
               server role = standalone server
               map to guest = never
               server min protocol = SMB2_10
               {{protocol}}
               server signing = {{(requireSigning ? "mandatory" : "auto")}}
               log level = 1
               [Data]
               path = /shared
               read only = no
               valid users = {{SmbUser}}
               force user = {{SmbUser}}
               force group = smb
               [Small]
               path = /small
               read only = no
               valid users = {{SmbUser}}
               force user = {{SmbUser}}
               force group = smb
            """;
        var network = new NetworkBuilder().WithName($"bp-smb-{Guid.NewGuid():N}").Build();
        return new ContainerBuilder(SmbImage)
            .WithNetwork(network)
            .WithEnvironment("NAME", "Data")
            .WithEnvironment("USER", SmbUser)
            .WithEnvironment("PASS", SmbPassword)
            .WithResourceMapping(System.Text.Encoding.UTF8.GetBytes(config), FilePath.Of("/etc/samba/smb.conf"))
            .WithCreateParameterModifier(parameters =>
            {
                parameters.HostConfig ??= new();
                parameters.HostConfig.Tmpfs = new Dictionary<string, string> { ["/small"] = "size=1m" };
            })
            .WithWaitStrategy(Wait.ForUnixContainer().UntilCommandIsCompleted("bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/445"))
            .Build();
    });

    private static SmbServer StartSmb()
    {
        var container = StartSmbContainer();
        return new SmbServer(container, container.IpAddress, "Data", "Small", SmbUser, SmbPassword);
    }

    private static string HostKeyFingerprint(string host, int port)
    {
        string? fingerprint = null;
        using var client = new SftpClient(host, port, SftpUser, SftpPassword);
        client.HostKeyReceived += (_, e) =>
        {
            fingerprint = "SHA256:" + Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=');
            e.CanTrust = true;
        };
        client.Connect();
        return fingerprint ?? throw new InvalidOperationException("The SFTP server presented no host key.");
    }
    private static string HostKeyFingerprint(string host, int port, string user, string password)
    {
        string? fingerprint = null;
        using var client = new SftpClient(host, port, user, password);
        client.HostKeyReceived += (_, e) =>
        {
            fingerprint = "SHA256:" + Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=');
            e.CanTrust = true;
        };
        client.Connect();
        return fingerprint ?? throw new InvalidOperationException("The SFTP server presented no host key.");
    }

    internal static FtpTlsCertificate CreateFtpCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var fingerprint = "SHA256:" + Convert.ToBase64String(SHA256.HashData(certificate.RawData)).TrimEnd('=');
        var pem = rsa.ExportPkcs8PrivateKeyPem() + "\n" + certificate.ExportCertificatePem();
        return new FtpTlsCertificate(fingerprint, pem);
    }

    internal static FtpServer StartFtp(bool tls, FtpTlsCertificate? certificate = null, bool small = false, bool requireSessionReuse = false,
        bool publish = false, string? deniedCommands = null)
    {
        var dataPort = publish ? FreeTcpPort() : 21100;
        var maxDataPort = publish ? dataPort : 21110;
        var config = $$"""
            listen=YES
            listen_ipv6=NO
            background=NO
            anonymous_enable=NO
            local_enable=YES
            guest_enable=YES
            virtual_use_local_privs=YES
            write_enable=YES
            pam_service_name=vsftpd_virtual
            user_sub_token=$USER
            local_root=/home/vsftpd/$USER
            chroot_local_user=YES
            allow_writeable_chroot=YES
            hide_ids=YES
            seccomp_sandbox=NO
            pasv_enable=YES
            pasv_min_port={{ dataPort }}
            pasv_max_port={{ maxDataPort }}
            xferlog_enable=YES
            xferlog_file=/var/log/vsftpd/vsftpd.log
            ssl_enable={{ (tls ? "YES" : "NO") }}
            rsa_cert_file=/etc/ssl/private/vsftpd.pem
            rsa_private_key_file=/etc/ssl/private/vsftpd.pem
            allow_anon_ssl=NO
            force_local_logins_ssl={{ (tls ? "YES" : "NO") }}
            force_local_data_ssl={{ (tls ? "YES" : "NO") }}
            require_ssl_reuse={{ (requireSessionReuse ? "YES" : "NO") }}
            ssl_ciphers=ECDHE-RSA-AES256-GCM-SHA384:ECDHE-RSA-AES128-GCM-SHA256
            ssl_sslv2=NO
            ssl_sslv3=NO
            """;
        if (!string.IsNullOrWhiteSpace(deniedCommands)) config += $"\ncmds_denied={deniedCommands}";
        var setup = "printf '%s\\n' \"$BP_VSFTPD_CONF\" > /etc/vsftpd/vsftpd.conf && chown root:root /etc/vsftpd/vsftpd.conf && chmod 644 /etc/vsftpd/vsftpd.conf; " +
            "if [ -n \"$BP_VSFTPD_PEM\" ]; then mkdir -p /etc/ssl/private && printf '%s\\n' \"$BP_VSFTPD_PEM\" > /etc/ssl/private/vsftpd.pem && chown root:root /etc/ssl/private/vsftpd.pem && chmod 600 /etc/ssl/private/vsftpd.pem; fi; " +
            "exec /usr/sbin/run-vsftpd.sh";
        var builder = new ContainerBuilder(FtpImage)
            .WithName($"bp1334-ftp-{Guid.NewGuid():N}")
            .WithEntrypoint("/bin/sh", "-c", setup)
            .WithEnvironment("BP_VSFTPD_CONF", config)
            .WithEnvironment("BP_VSFTPD_PEM", certificate?.Pem ?? string.Empty)
            .WithEnvironment("FTP_USER", FtpUser)
            .WithEnvironment("FTP_PASS", FtpPassword)
            .WithEnvironment("LOG_STDOUT", "Yes.")
            .WithEnvironment("PASV_MIN_PORT", dataPort.ToString())
            .WithEnvironment("PASV_MAX_PORT", maxDataPort.ToString())
            .WithWaitStrategy(Wait.ForUnixContainer().UntilCommandIsCompleted("bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/21"));
        if (small)
        {
            builder = builder.WithCreateParameterModifier(parameters =>
            {
                parameters.HostConfig ??= new();
                parameters.HostConfig.Tmpfs = new Dictionary<string, string> { ["/home/vsftpd"] = "size=1m" };
            });
        }
        if (publish)
        {
            builder = builder.WithPortBinding(21, assignRandomHostPort: true).WithPortBinding(dataPort, dataPort);
        }
        var network = new NetworkBuilder().WithName($"bp1334-ftp-{Guid.NewGuid():N}").Build();
        builder = builder.WithNetwork(network);
        var container = Start(builder.Build);
        var host = publish ? "localhost" : container.IpAddress;
        var port = publish ? container.GetMappedPublicPort(21) : 21;
        return new FtpServer(container, network, host, FtpUser, FtpPassword, certificate?.Fingerprint, port);
    }

    private static int FreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static S3TargetServer StartS3()
    {
        var config = $$"""{"identities":[{"name":"admin","credentials":[{"accessKey":"{{S3AccessKey}}","secretKey":"{{S3SecretKey}}"}],"actions":["Admin","Read","Write","List"]}]}""";
        var container = Start(() => new ContainerBuilder(S3Image)
            .WithNetwork(Network)
            .WithPortBinding(8333, assignRandomHostPort: true)
            .WithResourceMapping(System.Text.Encoding.UTF8.GetBytes(config), FilePath.Of("/etc/seaweedfs/s3.json"))
            .WithCommand("server", "-s3", "-s3.config=/etc/seaweedfs/s3.json", "-dir=/data", "-volume.max=1000")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Start Seaweed S3 API Server"))
            .Build());
        return new S3TargetServer(container.Hostname, container.GetMappedPublicPort(8333), S3AccessKey, S3SecretKey);
    }
}

internal sealed record S3TargetServer(string Host, int Port, string AccessKey, string SecretKey)
{
    public Uri Endpoint => new($"http://{Host}:{Port}");
}


internal sealed record MsSqlServer(string Host, int Port, string User, string Password, string StagingServerDirectory, string StagingAgentDirectory)
{
    public static MsSqlServer? FromEnvironment() => Environment.GetEnvironmentVariable("BACKUP_PLATFORM_TEST_MSSQL_HOST") is not { Length: > 0 } host ? null
        : new(host, int.Parse(Required("PORT"), System.Globalization.CultureInfo.InvariantCulture), Required("USER"), Required("PASSWORD"), Required("STAGING_SERVER_DIR"), Required("STAGING_AGENT_DIR"));

    public static MsSqlServer ForAgentHost => FromEnvironment() ?? TestContainers.AgentHostMsSqlServer;

    private static string Required(string name) => Environment.GetEnvironmentVariable("BACKUP_PLATFORM_TEST_MSSQL_" + name) is { Length: > 0 } value
        ? value : throw new InvalidOperationException($"BACKUP_PLATFORM_TEST_MSSQL_HOST is set, so BACKUP_PLATFORM_TEST_MSSQL_{name} must be set too.");
}

internal sealed record SmbServer(IContainer Container, string Host, string Share, string SmallShare, string User, string Password);

internal sealed record FtpTlsCertificate(string Fingerprint, string Pem);

internal sealed record FtpServer(IContainer Container, DotNet.Testcontainers.Networks.INetwork Network, string Host, string User, string Password, string? Fingerprint, int Port = 21) : IAsyncDisposable
{
    public async ValueTask DisposeAsync()
    {
        await Container.DisposeAsync();
        await Network.DisposeAsync();
    }
}

internal sealed record SftpServer(string Host, int Port, string User, string Password, string Fingerprint, string BaseDirectory)
{
    public static SftpServer Current => Environment.GetEnvironmentVariable("BACKUP_PLATFORM_TEST_SFTP_HOST") is not { Length: > 0 } host ? TestContainers.SftpServer
        : new(host, int.Parse(Required("PORT"), System.Globalization.CultureInfo.InvariantCulture), Required("USER"), Required("PASSWORD"), Required("FINGERPRINT"),
            Environment.GetEnvironmentVariable("BACKUP_PLATFORM_TEST_SFTP_BASE_DIR") is { Length: > 0 } baseDirectory ? baseDirectory : "/upload");

    private static string Required(string name) => Environment.GetEnvironmentVariable("BACKUP_PLATFORM_TEST_SFTP_" + name) is { Length: > 0 } value
        ? value : throw new InvalidOperationException($"BACKUP_PLATFORM_TEST_SFTP_HOST is set, so BACKUP_PLATFORM_TEST_SFTP_{name} must be set too.");
}
