using System.Text;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Monitoring;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Monitoring;

namespace BackupPlatform.Api.Monitoring;

public sealed record FailedRunDigestContent(string Title, string Body, int Workspaces, int Runs, int ListedRuns);

public static class FailedRunDigest
{
    public const string ConditionKey = "runs:digest";
    public const string AuditPath = "/platform/audit";
    private const int MaximumWorkspaceNameLength = PlatformAlertCondition.MaximumSubjectLength;

    public static FailedRunDigestContent? Build(IReadOnlyList<FailedRunDigestRow> rows, int maxRuns, string? publicBaseUrl)
    {
        if (rows.Count == 0) return null;
        var workspaces = Workspaces(rows);
        var runs = workspaces.Sum(workspace => workspace.Count);
        var baseUrl = publicBaseUrl?.TrimEnd('/') ?? string.Empty;
        var body = new StringBuilder(
            $"{runs} backup {(runs == 1 ? "run" : "runs")} failed in {workspaces.Count} {(workspaces.Count == 1 ? "workspace" : "workspaces")}.");
        var listed = 0;
        for (var index = 0; index < workspaces.Count; index++)
        {
            var workspace = workspaces[index];
            if (index > 0 && listed + workspace.Count > maxRuns) break;
            var segment = Segment(workspace, baseUrl);
            var reserve = OverflowLine(runs - listed - workspace.Count, baseUrl).Length + 1;
            if (body.Length + segment.Length + reserve + 1 > PlatformAlertDelivery.MaximumBodyLength)
            {
                if (index > 0) break;
                segment = SummarySegment(workspace, baseUrl);
                if (body.Length + segment.Length + reserve + 1 > PlatformAlertDelivery.MaximumBodyLength) break;
            }
            body.Append(' ').Append(segment);
            listed += workspace.Count;
        }
        if (runs > listed) body.Append(' ').Append(OverflowLine(runs - listed, baseUrl));
        return new FailedRunDigestContent(
            $"Backup failures: {runs} {(runs == 1 ? "run" : "runs")}",
            body.ToString(),
            workspaces.Count, runs, listed);
    }

    private static List<Workspace> Workspaces(IReadOnlyList<FailedRunDigestRow> rows) =>
        rows.GroupBy(row => row.TenantId)
            .Select(group =>
            {
                var newest = group.OrderByDescending(row => row.LatestCompletedAt).ThenByDescending(row => row.RepresentativeRunId).First();
                return new Workspace(
                    group.Key, newest.TenantName, group.Sum(row => row.Count),
                    newest.RepresentativeJobId, newest.RepresentativeRunId,
                    group.Select(row => (row.TerminalReason, row.Count)).ToList());
            })
            .OrderByDescending(workspace => workspace.Count)
            .ThenBy(workspace => workspace.Name, StringComparer.Ordinal)
            .ToList();

    private static string Segment(Workspace workspace, string baseUrl) =>
        $"{Head(workspace)} workspace {WorkspaceLink(workspace, baseUrl)} " +
        $"job {baseUrl}/tenants/{workspace.TenantId:D}/backup-jobs/{workspace.JobId:D} " +
        $"run {baseUrl}/tenants/{workspace.TenantId:D}/backup-runs/{workspace.RunId:D}";

    private static string SummarySegment(Workspace workspace, string baseUrl) =>
        $"{Head(workspace)} workspace {WorkspaceLink(workspace, baseUrl)}";

    private static string Head(Workspace workspace) =>
        $"{Shorten(workspace.Name)}: {workspace.Count} failed{(Summary(workspace.Causes) is { } causes ? $" ({causes})" : string.Empty)}";

    private static string WorkspaceLink(Workspace workspace, string baseUrl) => $"{baseUrl}/platform/tenants/{workspace.TenantId:D}";

    private static string? Summary(IReadOnlyList<(string? TerminalReason, int Count)> causes)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (reason, count) in causes)
        {
            var text = CauseText(reason);
            counts[text] = counts.GetValueOrDefault(text) + count;
        }
        if (counts.Count == 0) return null;
        var ordered = counts.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).ToList();
        var named = ordered.Take(2).Select(pair => (Text: pair.Key, Count: pair.Value)).ToList();
        var rest = ordered.Skip(2).Sum(pair => pair.Value);
        if (rest > 0)
        {
            var other = named.FindIndex(pair => pair.Text == "other");
            if (other >= 0) named[other] = ("other", named[other].Count + rest);
            else named.Add(("other", rest));
        }
        return string.Join(", ", named.Select(pair => $"{pair.Text} {pair.Count}"));
    }

    private static string CauseText(string? code)
    {
        if (code is null || !BackupFailureCodes.IsKnown(code)) return "other";
        var text = BackupOrchestrator.Reason(code);
        if (text is null) return "other";
        var trimmed = text.Trim().TrimEnd('.');
        if (trimmed.StartsWith("The ", StringComparison.Ordinal)) trimmed = trimmed[4..];
        return trimmed.Length == 0 ? "other" : char.ToLowerInvariant(trimmed[0]) + trimmed[1..];
    }

    private static string OverflowLine(int remaining, string baseUrl) => $"and {remaining} more: {baseUrl}{AuditPath}";

    private static string Shorten(string value) =>
        value.Length <= MaximumWorkspaceNameLength ? value : value[..(MaximumWorkspaceNameLength - 1)] + "…";

    private sealed record Workspace(
        Guid TenantId, string Name, int Count, Guid JobId, Guid RunId, IReadOnlyList<(string? TerminalReason, int Count)> Causes);
}
