using BackupPlatform.Contracts.Discovery;

namespace BackupPlatform.Agent.Core.Discovery;

public sealed record DetectedInstance
{
    public required string Engine { get; init; }
    public required string Source { get; init; }

    public required string Key { get; init; }
    public required string DisplayName { get; init; }
    public string? InstanceName { get; init; }
    public string Host { get; init; } = "localhost";

    public int? Port { get; init; }
    public string? Version { get; init; }
    public string? Edition { get; init; }
    public string? HostPlatform { get; init; }
    public string? ContainerName { get; init; }
    public string? ContainerImage { get; init; }

    public string Reachability { get; init; } = DiscoveryReachability.Unknown;

    public string? ReasonCode { get; init; }
}

public sealed record DetectionResult(string Status, string? ReasonCode, IReadOnlyList<DetectedInstance> Instances)
{
    public static DetectionResult Scanned(IReadOnlyList<DetectedInstance> instances) => new(DiscoverySourceStates.Scanned, null, instances);

    public static DetectionResult Unavailable(string reasonCode) => new(DiscoverySourceStates.Unavailable, reasonCode, []);

    public static DetectionResult Disabled(string reasonCode) => new(DiscoverySourceStates.Disabled, reasonCode, []);

    public static DetectionResult Failed(string reasonCode) => new(DiscoverySourceStates.Failed, reasonCode, []);
}

public sealed record DiscoveryDetectionContext(bool IncludeDocker);

public interface IInstanceDetector
{
    string Source { get; }

    Task<DetectionResult> DetectAsync(DiscoveryDetectionContext context, CancellationToken cancellationToken);
}
