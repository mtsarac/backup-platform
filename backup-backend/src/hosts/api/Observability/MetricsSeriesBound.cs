namespace BackupPlatform.Api.Observability;

public static class MetricsSeriesBound
{
    public const int PlatformMeter = 23;
    public const int AspNetCoreMeters = 259;
    public const int RuntimeMeter = 29;
    public const int Exporter = 1;
    public const int HttpClientMeter = 53;

    public const int FixedSeries = PlatformMeter + AspNetCoreMeters + HttpClientMeter + RuntimeMeter + Exporter;
}
