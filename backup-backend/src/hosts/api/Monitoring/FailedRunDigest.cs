using System.Text;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Monitoring;
using BackupPlatform.Domain.Monitoring;

namespace BackupPlatform.Api.Monitoring;

public sealed record FailedRunDigestContent(string Title, string Body, int Workspaces, int Runs, int ListedRuns);

public static class FailedRunDigest
{
    public const string ConditionKey = "runs:digest";
    public const string AuditPath = "/platform/audit";
    private const string UnknownCode = "not-a-code";
    private const int MaximumWorkspaceNameLength = PlatformAlertCondition.MaximumSubjectLength;

    public static FailedRunDigestContent? Build(
        IReadOnlyList<FailedRunDigestWorkspace> workspaces, IReadOnlyList<FailedRunDigestCause> causes, int maxRuns, string? publicBaseUrl)
    {
        if (workspaces.Count == 0) return null;
        var runs = workspaces.Sum(workspace => workspace.Count);
        var baseUrl = publicBaseUrl?.TrimEnd('/') ?? string.Empty;
        var ordered = workspaces.OrderByDescending(workspace => workspace.Count).ThenBy(workspace => workspace.TenantName, StringComparer.Ordinal).ToList();
        var causesByTenant = causes.GroupBy(cause => cause.TenantId)
            .ToDictionary(group => group.Key, group => Summarize(group));
        var body = new StringBuilder(
            $"{runs} backup {(runs == 1 ? "run" : "runs")} failed in {workspaces.Count} {(workspaces.Count == 1 ? "workspace" : "workspaces")}.");
        var listed = 0;
        foreach (var workspace in ordered)
        {
            if (listed + workspace.Count > maxRuns) break;
            var segment = Segment(workspace, causesByTenant.GetValueOrDefault(workspace.TenantId), baseUrl);
            var reserve = OverflowLine(runs - listed - workspace.Count, baseUrl).Length + 1;
            if (body.Length + segment.Length + reserve + 1 > PlatformAlertDelivery.MaximumBodyLength) break;
            body.Append(' ').Append(segment);
            listed += workspace.Count;
        }
        if (runs > listed) body.Append(' ').Append(OverflowLine(runs - listed, baseUrl));
        return new FailedRunDigestContent(
            $"Backup failures: {runs} {(runs == 1 ? "run" : "runs")}",
            body.ToString(),
            workspaces.Count, runs, listed);
    }

    private static string Segment(FailedRunDigestWorkspace workspace, string? causes, string baseUrl) =>
        $"{Shorten(workspace.TenantName)}: {workspace.Count} failed{(causes is null ? string.Empty : $" ({causes})")} " +
        $"workspace {baseUrl}/platform/tenants/{workspace.TenantId:D} " +
        $"job {baseUrl}/tenants/{workspace.TenantId:D}/backup-jobs/{workspace.RepresentativeJobId:D} " +
        $"run {baseUrl}/tenants/{workspace.TenantId:D}/backup-runs/{workspace.RepresentativeRunId:D}";

    private static string? Summarize(IEnumerable<FailedRunDigestCause> causes)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var cause in causes)
        {
            var text = CauseText(cause.TerminalReason);
            counts[text] = counts.GetValueOrDefault(text) + cause.Count;
        }
        if (counts.Count == 0) return null;
        var ordered = counts.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).ToList();
        var summary = new StringBuilder();
        foreach (var (text, count) in ordered.Take(2))
        {
            if (summary.Length > 0) summary.Append(", ");
            summary.Append(text).Append(' ').Append(count);
        }
        var rest = ordered.Skip(2).Sum(pair => pair.Value);
        if (rest > 0) summary.Append(", other ").Append(rest);
        return summary.ToString();
    }

    private static string CauseText(string? code)
    {
        var text = BackupOrchestrator.Reason(code ?? UnknownCode);
        if (text is null || text == BackupOrchestrator.Reason(UnknownCode)) return "other";
        var trimmed = text.Trim().TrimEnd('.');
        if (trimmed.StartsWith("The ", StringComparison.Ordinal)) trimmed = trimmed[4..];
        return trimmed.Length == 0 ? "other" : char.ToLowerInvariant(trimmed[0]) + trimmed[1..];
    }

    private static string OverflowLine(int remaining, string baseUrl) => $"and {remaining} more: {baseUrl}{AuditPath}";

    private static string Shorten(string value) =>
        value.Length <= MaximumWorkspaceNameLength ? value : value[..(MaximumWorkspaceNameLength - 1)] + "…";
}
