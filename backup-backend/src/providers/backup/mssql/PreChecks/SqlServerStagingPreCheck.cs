using System.Globalization;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL.Backup;

namespace BackupPlatform.BackupProviders.MSSQL.PreChecks;

internal enum SqlServerStagingProbeOutcome
{
    CreatedAndVisible = 0,

    CreatedAndVisibleLeftover,

    CreatedNotVisible,

    PermissionDenied,

    ServerOsFailure,

    ServerDirectoryMissing,

    Failed
}

internal sealed record SqlServerBackupSizeEstimate(long Bytes, bool IsUpperBound);

internal sealed record SqlServerStagingFacts(
    StagingAgentAccess AgentAccess,
    SqlServerStagingProbeOutcome? Probe,
    SqlServerBackupSizeEstimate? Estimate,
    bool CompressionRequested);

internal static class SqlServerStagingPreCheck
{
    public static IReadOnlyList<BackupPreCheckItem> Evaluate(SqlServerStagingFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        var items = new List<BackupPreCheckItem> { CheckAgentAccess(facts.AgentAccess) };
        if (items[0].Status == BackupPreCheckStatus.Failed || facts.Probe is not { } probe)
        {
            items.AddRange(Skipped(BackupPreCheckIds.StagingServerWritable, BackupPreCheckIds.StagingMapping, BackupPreCheckIds.StagingDiskSpace));
            return items;
        }

        items.AddRange(CheckProbe(probe));
        items.Add(CheckDiskSpace(facts.AgentAccess, facts.Estimate, facts.CompressionRequested));
        return items;
    }

    public static IReadOnlyList<string> CheckIds { get; } =
    [
        BackupPreCheckIds.StagingAgentAccess,
        BackupPreCheckIds.StagingServerWritable,
        BackupPreCheckIds.StagingMapping,
        BackupPreCheckIds.StagingDiskSpace
    ];

    public static BackupPreCheckItem CheckAgentAccess(StagingAgentAccess access)
    {
        ArgumentNullException.ThrowIfNull(access);
        const string id = BackupPreCheckIds.StagingAgentAccess;
        const string scope = " This is the agent process' own access; it says nothing about the SQL Server service account.";

        if (!access.DirectoryExists)
        {
            return Item(id, BackupPreCheckStatus.Failed, SqlServerPreCheckReasons.StagingAgentDirectoryMissing,
                "The staging directory does not exist on the agent's side." + scope);
        }

        if (!access.CanList)
        {
            return Item(id, BackupPreCheckStatus.Failed, SqlServerPreCheckReasons.StagingAgentNotListable,
                "The agent cannot list the staging directory." + scope);
        }

        if (!access.CanWrite)
        {
            return Item(id, BackupPreCheckStatus.Failed, SqlServerPreCheckReasons.StagingAgentNotWritable,
                "The agent cannot create and delete files in the staging directory." + scope);
        }

        return Item(id, BackupPreCheckStatus.Passed, SqlServerPreCheckReasons.StagingAgentAccessible,
            "The agent can list, write and delete in the staging directory." + scope);
    }

    private static IEnumerable<BackupPreCheckItem> CheckProbe(SqlServerStagingProbeOutcome probe)
    {
        const string writable = BackupPreCheckIds.StagingServerWritable;
        const string mapping = BackupPreCheckIds.StagingMapping;

        switch (probe)
        {
            case SqlServerStagingProbeOutcome.CreatedAndVisible:
                yield return Item(writable, BackupPreCheckStatus.Passed, SqlServerPreCheckReasons.StagingServerWritable,
                    "SQL Server created a probe directory in the staging directory, so its service account can write there.");
                yield return Item(mapping, BackupPreCheckStatus.Passed, SqlServerPreCheckReasons.StagingMappingVerified,
                    "The agent saw the probe directory SQL Server created, so both sides name the same storage.");
                break;
            case SqlServerStagingProbeOutcome.CreatedAndVisibleLeftover:
                yield return Item(writable, BackupPreCheckStatus.Passed, SqlServerPreCheckReasons.StagingServerWritable,
                    "SQL Server created a probe directory in the staging directory, so its service account can write there.");
                yield return Item(mapping, BackupPreCheckStatus.Warning, SqlServerPreCheckReasons.ProbeLeftover,
                    "Both sides name the same storage, but the agent could not remove the probe directory (named bp_probe_*) afterwards; remove it manually.");
                break;
            case SqlServerStagingProbeOutcome.CreatedNotVisible:
                yield return Item(writable, BackupPreCheckStatus.Passed, SqlServerPreCheckReasons.StagingServerWritable,
                    "SQL Server created a probe directory in the staging directory, so its service account can write there.");
                yield return Item(mapping, BackupPreCheckStatus.Failed, SqlServerPreCheckReasons.StagingMappingMismatch,
                    "The agent cannot see the directory SQL Server just created: the server and agent staging directories are not the same storage. "
                    + "Check the mapping. A probe directory (named bp_probe_*) may remain on the server.");
                break;
            case SqlServerStagingProbeOutcome.PermissionDenied:
                yield return Item(writable, BackupPreCheckStatus.Warning, SqlServerPreCheckReasons.StagingServerWriteUnverifiable,
                    "This login cannot probe the staging directory from the server's side, so write access of the SQL Server service account is not verified. "
                    + "The backup itself checks at its start and fails fast.");
                yield return Item(mapping, BackupPreCheckStatus.Warning, SqlServerPreCheckReasons.StagingServerWriteUnverifiable,
                    "This login cannot probe the staging directory, so the server/agent mapping is not verified. The backup fails fast if the agent does not see the file SQL Server writes.");
                break;
            case SqlServerStagingProbeOutcome.ServerOsFailure:
                yield return Item(writable, BackupPreCheckStatus.Failed, SqlServerPreCheckReasons.StagingServerCannotWrite,
                    "The operating system refused SQL Server's service account to create a directory in the staging directory. "
                    + "Check that the directory exists on the server and that the account may write to it.");
                yield return Skipped(mapping);
                break;
            case SqlServerStagingProbeOutcome.ServerDirectoryMissing:
                yield return Item(writable, BackupPreCheckStatus.Failed, SqlServerPreCheckReasons.StagingServerDirectoryMissing,
                    "The staging directory does not exist on the database server. The pre-check never creates it; create it and let the SQL Server service account write there.");
                yield return Skipped(mapping);
                break;
            default:
                yield return Item(writable, BackupPreCheckStatus.Warning, SqlServerPreCheckReasons.StagingProbeFailed,
                    "The server-side probe of the staging directory failed unexpectedly, so write access is not verified. Details are in the agent log.");
                yield return Item(mapping, BackupPreCheckStatus.Warning, SqlServerPreCheckReasons.StagingProbeFailed,
                    "The server-side probe failed unexpectedly, so the server/agent mapping is not verified.");
                break;
        }
    }

    public static BackupPreCheckItem CheckDiskSpace(StagingAgentAccess access, SqlServerBackupSizeEstimate? estimate, bool compressionRequested)
    {
        ArgumentNullException.ThrowIfNull(access);
        const string id = BackupPreCheckIds.StagingDiskSpace;
        const string side = " (free space is measured on the agent's side of the staging directory)";

        if (access.FreeBytes is not { } free)
        {
            return Item(id, BackupPreCheckStatus.Warning, SqlServerPreCheckReasons.DiskSpaceUnknown,
                "The free space of the staging volume could not be read on the agent's side.");
        }

        if (estimate is null)
        {
            return Item(id, BackupPreCheckStatus.Warning, SqlServerPreCheckReasons.DiskSpaceUnknown,
                "The size of the backup could not be estimated, so the free space cannot be compared." + side);
        }

        var description = $"estimated size {FormatBytes(estimate.Bytes)}{(estimate.IsUpperBound ? " (an upper bound: allocated file sizes)" : string.Empty)}, free {FormatBytes(free)}{side}";
        if (free >= estimate.Bytes)
        {
            return Item(id, BackupPreCheckStatus.Passed, SqlServerPreCheckReasons.DiskSpaceSufficient, "The staging volume has enough free space: " + description + ".");
        }

        return estimate.IsUpperBound || compressionRequested
            ? Item(id, BackupPreCheckStatus.Warning, SqlServerPreCheckReasons.DiskSpaceEstimateUncertain,
                "The free space is below the estimate, which may overstate the backup (upper bound or compression): " + description + ".")
            : Item(id, BackupPreCheckStatus.Failed, SqlServerPreCheckReasons.DiskSpaceInsufficient,
                "The staging volume does not have enough free space: " + description + ".") with
            {
                StagingNeededBytes = estimate.Bytes, StagingAvailableBytes = free
            };
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{value:0.#} {units[unit]}");
    }

    private static IEnumerable<BackupPreCheckItem> Skipped(params string[] ids) => ids.Select(Skipped);

    private static BackupPreCheckItem Skipped(string id) =>
        Item(id, BackupPreCheckStatus.Skipped, SqlServerPreCheckReasons.PrerequisiteFailed, "Not evaluated because an earlier check failed.");

    private static BackupPreCheckItem Item(string id, BackupPreCheckStatus status, string reason, string message) =>
        new(id, status, reason, message, status == BackupPreCheckStatus.Failed ? SqlServerFailureCauses.ForPreCheckReason(reason) : BackupFailureCause.Unclassified);
}
