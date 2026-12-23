namespace BackupPlatform.Api.Observability;

// Series one API host exports to Prometheus, measured on .NET 10 in an isolated test process.
// No meter carries a storage area, tenant or agent label: the document held 298 series with 0, 4 and 8
// storage areas, so nothing grows with the areas.
public static class MetricsSeriesBound
{
    // BackupPlatform meter: agent heartbeat maximum and five bucket series.
    public const int PlatformMeter = 6;
    // ASP.NET Core meters: authentication 53, authorization 2, rate limiting 38, routing 10 and
    // http server 156 (nine streams of 15 buckets, sum and count, plus three active requests).
    // Growth: one more method, route or status stream adds 17 series and one more route one active
    // requests series; a host serving network storage can also add http client streams.
    public const int AspNetCoreMeters = 259;
    // System.Runtime without dotnet_exceptions_total, which is process-wide: one series per exception
    // type the process has seen, including tests that ran before this class.
    public const int RuntimeMeter = 29;
    // Prometheus exporter target_info.
    public const int Exporter = 1;

    public const int FixedSeries = PlatformMeter + AspNetCoreMeters + RuntimeMeter + Exporter;
}
