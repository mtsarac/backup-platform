namespace BackupPlatform.ManagedService.Quota;

public sealed class QuotaOptions
{
    public TimeSpan ReservationTimeToLive { get; set; } = TimeSpan.FromHours(6);
    public bool MaintenanceEnabled { get; set; } = true;
    public TimeSpan MaintenanceInterval { get; set; } = TimeSpan.FromMinutes(5);
    public TimeSpan ReconcileAfter { get; set; } = TimeSpan.FromHours(1);
    public int MaintenanceBatchSize { get; set; } = 50;

    public void ThrowIfInvalid()
    {
        if (ReservationTimeToLive < TimeSpan.FromMinutes(1) || ReservationTimeToLive > TimeSpan.FromDays(7))
        {
            throw new InvalidOperationException("ManagedService:Quota:ReservationTimeToLive must be between 1 minute and 7 days.");
        }
        if (MaintenanceInterval < TimeSpan.FromSeconds(1) || MaintenanceInterval > TimeSpan.FromDays(1))
        {
            throw new InvalidOperationException("ManagedService:Quota:MaintenanceInterval must be between 1 second and 1 day.");
        }
        if (ReconcileAfter < TimeSpan.Zero || ReconcileAfter > TimeSpan.FromDays(30))
        {
            throw new InvalidOperationException("ManagedService:Quota:ReconcileAfter must be between 0 and 30 days.");
        }
        if (MaintenanceBatchSize is < 1 or > 1000)
        {
            throw new InvalidOperationException("ManagedService:Quota:MaintenanceBatchSize must be between 1 and 1000.");
        }
    }
}
