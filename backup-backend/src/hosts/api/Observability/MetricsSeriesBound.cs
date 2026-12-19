namespace BackupPlatform.Api.Observability;

public static class MetricsSeriesBound
{
    public const int FixedSeries = 600;
    public const int PerAreaSeries = 2;

    public static int For(int areaCount) => FixedSeries + (PerAreaSeries * Math.Max(0, areaCount));
}
