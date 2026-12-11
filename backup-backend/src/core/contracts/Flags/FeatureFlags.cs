namespace BackupPlatform.Contracts.Flags;

public sealed record Feature(string Key, bool EnabledByDefault);

public static class Features
{
    private static readonly List<Feature> all = [];
    public static IReadOnlyList<Feature> All => all;

    public static readonly Feature Sms = Register("sms", enabledByDefault: false);
    public static readonly Feature Smb = Register("smb", enabledByDefault: false);
    public static readonly Feature SizeAnomaly = Register("sizeAnomaly", enabledByDefault: false);
    public static readonly Feature WindowsVss = Register("windowsVss", enabledByDefault: false);
    public static readonly Feature LinuxSnapshots = Register("linuxSnapshots", enabledByDefault: false);
    public static readonly Feature ExternalSecrets = Register("externalSecrets", enabledByDefault: false);
    public static readonly Feature ReplicaRepair = Register("replicaRepair", enabledByDefault: true);
    public static readonly Feature MountedCentral = Register("mountedCentral", enabledByDefault: false);

    private static Feature Register(string key, bool enabledByDefault)
    {
        var feature = new Feature(key, enabledByDefault);
        all.Add(feature);
        return feature;
    }
}

public sealed class FeatureFlags(Func<string, bool?> configured)
{
    public bool IsEnabled(Feature feature) => configured(feature.Key) ?? feature.EnabledByDefault;
}
