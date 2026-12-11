using System.Globalization;

namespace BackupPlatform.Agent.Core.Connectivity;

public sealed class AgentConnectivityOptions
{
    public static readonly TimeSpan MinimumHeartbeatInterval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan MaximumHeartbeatInterval = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan MinimumPollInterval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan MaximumPollInterval = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan MaximumPushFallbackDelay = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan MaximumReconnectDelay = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan MinimumPollSpacingLowerBound = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan MinimumPollSpacingUpperBound = TimeSpan.FromMinutes(1);

    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(30);

    public bool PollWhilePushConnected { get; set; }

    public TimeSpan PushFallbackDelay { get; set; } = TimeSpan.FromSeconds(20);

    public TimeSpan ReconnectBaseDelay { get; set; } = TimeSpan.FromSeconds(1);

    public TimeSpan ReconnectMaxDelay { get; set; } = TimeSpan.FromSeconds(60);

    public TimeSpan MinimumPollSpacing { get; set; } = TimeSpan.FromSeconds(2);

    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        CheckRange(problems, nameof(HeartbeatInterval), HeartbeatInterval, MinimumHeartbeatInterval, MaximumHeartbeatInterval);
        CheckRange(problems, nameof(PollInterval), PollInterval, MinimumPollInterval, MaximumPollInterval);
        CheckRange(problems, nameof(PushFallbackDelay), PushFallbackDelay, TimeSpan.Zero, MaximumPushFallbackDelay);
        CheckRange(problems, nameof(MinimumPollSpacing), MinimumPollSpacing, MinimumPollSpacingLowerBound, MinimumPollSpacingUpperBound);
        var baseValid = ReconnectBaseDelay > TimeSpan.Zero && ReconnectBaseDelay <= MaximumReconnectDelay;
        if (!baseValid)
        {
            problems.Add(string.Create(CultureInfo.InvariantCulture,
                $"{nameof(ReconnectBaseDelay)} must be greater than {TimeSpan.Zero} and at most {MaximumReconnectDelay} (was {ReconnectBaseDelay})."));
        }
        if (ReconnectMaxDelay > MaximumReconnectDelay)
        {
            problems.Add(string.Create(CultureInfo.InvariantCulture,
                $"{nameof(ReconnectMaxDelay)} must be at most {MaximumReconnectDelay} (was {ReconnectMaxDelay})."));
        }
        else if (ReconnectMaxDelay < ReconnectBaseDelay)
        {
            problems.Add(string.Create(CultureInfo.InvariantCulture,
                $"{nameof(ReconnectMaxDelay)} must not be smaller than {nameof(ReconnectBaseDelay)} (was {ReconnectMaxDelay}, base {ReconnectBaseDelay})."));
        }
        return problems;
    }

    private static void CheckRange(List<string> problems, string name, TimeSpan value, TimeSpan minimum, TimeSpan maximum)
    {
        if (value < minimum || value > maximum)
        {
            problems.Add(string.Create(CultureInfo.InvariantCulture, $"{name} must be between {minimum} and {maximum} (was {value})."));
        }
    }
}
