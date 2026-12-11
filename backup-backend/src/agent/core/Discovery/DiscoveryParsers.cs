using System.Globalization;
using BackupPlatform.Contracts.Discovery;

namespace BackupPlatform.Agent.Core.Discovery;

internal sealed record DockerPortMapping(int? HostPort, int ContainerPort);

internal sealed record DockerContainer(string Name, string Image, IReadOnlyList<DockerPortMapping> Ports);

internal sealed record PostgreSqlCluster(string Version, string Name, int Port, string Status);

internal static class DiscoveryParsers
{
    public const int MssqlDefaultPort = 1433;
    public const int PostgreSqlDefaultPort = 5432;

    public static int? ParsePort(string? text) =>
        int.TryParse(text?.Trim().Trim('\'', '"'), NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535 ? port : null;


    public static string? ClassifyDockerEngine(string image, int containerPort)
    {
        var engine = EngineOfImage(image);
        return engine switch
        {
            DiscoveryEngines.MsSql when containerPort == MssqlDefaultPort => engine,
            DiscoveryEngines.PostgreSql when containerPort == PostgreSqlDefaultPort => engine,
            _ => null,
        };
    }

    public static string? EngineOfImage(string image)
    {
        var repository = image.ToLowerInvariant();
        var cut = repository.IndexOfAny(['@', ':']);
        if (cut >= 0 && !repository[cut..].Contains('/', StringComparison.Ordinal))
        {
            repository = repository[..cut];
        }
        if (repository.Contains("exporter", StringComparison.Ordinal))
        {
            return null;
        }
        if (repository.Contains("mssql", StringComparison.Ordinal) || repository.Contains("sql-server", StringComparison.Ordinal))
        {
            return DiscoveryEngines.MsSql;
        }
        return repository.Contains("postgres", StringComparison.Ordinal) || repository.Contains("postgis", StringComparison.Ordinal)
            || repository.Contains("timescaledb", StringComparison.Ordinal)
            ? DiscoveryEngines.PostgreSql
            : null;
    }


    public static ReadOnlySpan<byte> PostgreSqlSslRequest => [0x00, 0x00, 0x00, 0x08, 0x04, 0xD2, 0x16, 0x2F];

    public static bool IsPostgreSqlSslAnswer(byte answer) => answer is (byte)'S' or (byte)'N';

    public static byte[] BuildMsSqlPreLogin()
    {
        byte[] payload =
        [
            0x00, 0x00, 26, 0x00, 6,
            0x01, 0x00, 32, 0x00, 1,
            0x02, 0x00, 33, 0x00, 1,
            0x03, 0x00, 34, 0x00, 4,
            0x04, 0x00, 38, 0x00, 1,
            0xFF,
            0, 0, 0, 0, 0, 0,
            0x02,
            0x00,
            0, 0, 0, 0,
            0x00,
        ];
        var packet = new byte[8 + payload.Length];
        packet[0] = 0x12;
        packet[1] = 0x01;
        packet[2] = (byte)(packet.Length >> 8);
        packet[3] = (byte)packet.Length;
        packet[6] = 0x01;
        payload.CopyTo(packet, 8);
        return packet;
    }

    public static bool TryParsePreLoginResponse(ReadOnlySpan<byte> response, out string? version)
    {
        version = null;
        if (response.Length < 8 || response[0] != 0x04)
        {
            return false;
        }
        var payload = response[8..];
        for (var at = 0; at + 5 <= payload.Length && payload[at] != 0xFF; at += 5)
        {
            if (payload[at] != 0x00)
            {
                continue;
            }
            var offset = (payload[at + 1] << 8) | payload[at + 2];
            var length = (payload[at + 3] << 8) | payload[at + 4];
            if (length >= 6 && offset + 6 <= payload.Length)
            {
                version = string.Create(CultureInfo.InvariantCulture, $"{payload[offset]}.{payload[offset + 1]}.{(payload[offset + 2] << 8) | payload[offset + 3]}");
            }
            break;
        }
        return true;
    }


    public static int? ParsePostgreSqlConfPort(string text)
    {
        int? port = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            var comment = line.IndexOf('#');
            if (comment >= 0)
            {
                line = line[..comment].TrimEnd();
            }
            if (!line.StartsWith("port", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var rest = line[4..];
            if (rest.Length == 0 || (rest[0] != '=' && !char.IsWhiteSpace(rest[0])))
            {
                continue;
            }
            port = ParsePort(rest.TrimStart().TrimStart('=')) ?? port;
        }
        return port;
    }

    public static int? ParseMssqlConfTcpPort(string text)
    {
        var inNetwork = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                inNetwork = line.TrimEnd().Equals("[network]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            var equals = line.IndexOf('=');
            if (inNetwork && equals > 0 && line[..equals].Trim().Equals("tcpport", StringComparison.OrdinalIgnoreCase))
            {
                return ParsePort(line[(equals + 1)..]);
            }
        }
        return null;
    }

    public static PostgreSqlCluster? ParsePgLsClustersLine(string line)
    {
        var columns = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return columns.Length >= 4 && ParsePort(columns[2]) is { } port ? new PostgreSqlCluster(columns[0], columns[1], port, columns[3]) : null;
    }

    public static IReadOnlyList<string> ParseSystemdUnits(string output)
    {
        var units = new List<string>();
        foreach (var line in output.Split('\n'))
        {
            var first = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (first is not null && first.EndsWith(".service", StringComparison.Ordinal)
                && first[..^".service".Length] is var name
                && (name.StartsWith("mssql-server", StringComparison.Ordinal) || name.StartsWith("postgresql", StringComparison.Ordinal)))
            {
                units.Add(name);
            }
        }
        return units;
    }
}
