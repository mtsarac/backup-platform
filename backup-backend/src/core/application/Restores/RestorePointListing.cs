using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;

namespace BackupPlatform.Application.Restores;

public static class RestoreTargetTime
{
    public static void RequireWholeSeconds(DateTimeOffset? at)
    {
        if (at is { } time && time.Ticks % TimeSpan.TicksPerSecond != 0) throw new ArgumentException("A target time must be in whole seconds.", "at");
    }
}

public sealed record RestorePointQuery(Guid JobId, DateTimeOffset From, DateTimeOffset To, DateTimeOffset? At = null, bool Latest = false)
{
    public const int MaximumDays = 366;

    public void Validate()
    {
        if (JobId == Guid.Empty) throw new ArgumentException("A backup job is required.", nameof(JobId));
        if (To <= From) throw new ArgumentException("The end of the range must be after its start.", nameof(To));
        if (To - From > TimeSpan.FromDays(MaximumDays)) throw new ArgumentException($"The range cannot exceed {MaximumDays} days.", nameof(To));
        if (At is not null && Latest) throw new ArgumentException("A target time and the latest choice are exclusive.", nameof(At));
        RestoreTargetTime.RequireWholeSeconds(At);
    }
}

public sealed record RestorePointWindowView(DateTimeOffset EarliestAt, DateTimeOffset LatestAt, bool LatestIsConservative, int PathCount, string? BrokenReason, bool ExceedsKeepFor = false);

public static class RestorePointWindow
{
    public static RestorePointWindowView? From(IReadOnlyList<RestorePointPath> paths, (TimeSpan KeepFor, DateTimeOffset Now)? retention = null)
    {
        if (paths.Count == 0) return null;
        var latest = paths.MaxBy(path => path.LatestAt)!;
        var earliest = paths.Min(path => path.EarliestAt);
        return new(earliest, latest.LatestAt, latest.LatestIsConservative, paths.Count, latest.BrokenReason,
            retention is { } kept && NeedsOlderBackups(paths, kept.Now - kept.KeepFor, kept.Now));
    }

    private static bool NeedsOlderBackups(IReadOnlyList<RestorePointPath> paths, DateTimeOffset periodStart, DateTimeOffset now) =>
        paths.GroupBy(path => (path.DatabaseFamilyId, path.RecoveryForkId)).Any(stream => NeedsOlderBackups([.. stream], periodStart, now));

    private static bool NeedsOlderBackups(RestorePointPath[] paths, DateTimeOffset periodStart, DateTimeOffset now)
    {
        var fromInside = paths.Where(path => path.EarliestAt >= periodStart).SelectMany(RestorePointResolver.Segments)
            .OrderBy(range => range.EarliestAt).ToArray();
        return paths.Where(path => path.EarliestAt < periodStart).SelectMany(RestorePointResolver.Segments)
            .Any(range => range.LatestAt >= periodStart && range.EarliestAt <= now
                && !Covers(fromInside, range.EarliestAt > periodStart ? range.EarliestAt : periodStart, range.LatestAt < now ? range.LatestAt : now));
    }

    private static bool Covers(IReadOnlyList<RestorePointRange> ordered, DateTimeOffset from, DateTimeOffset to)
    {
        var reach = from;
        var found = false;
        foreach (var range in ordered)
        {
            if (range.EarliestAt > reach) break;
            if (range.LatestAt < reach) continue;
            reach = range.LatestAt;
            found = true;
        }
        return found && reach >= to;
    }
}

public interface IRestorePointStore
{
    Task<bool> ExistsAsync(TenantId tenantId, Guid jobId, CancellationToken cancellationToken);
    Task<IReadOnlyList<RestoreChainMember>> ListMembersAsync(TenantId tenantId, Guid jobId, DateTimeOffset now, CancellationToken cancellationToken);
}

public sealed class RestorePointService(IRestorePointStore store, TimeProvider time)
{
    public async Task<RestorePointResolution> ListAsync(TenantId tenantId, RestorePointQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenantId);
        query.Validate();
        if (!await store.ExistsAsync(tenantId, query.JobId, cancellationToken)) throw new JobNotFoundException();
        var now = time.GetUtcNow();
        var members = await store.ListMembersAsync(tenantId, query.JobId, now, cancellationToken);
        var resolution = RestorePointResolver.Resolve(members, query.At, now, query.Latest);
        return resolution with { Paths = [.. resolution.Paths.Where(path => path.LatestAt >= query.From && path.EarliestAt <= query.To)] };
    }
}

public sealed class JobNotFoundException : Exception
{
}
