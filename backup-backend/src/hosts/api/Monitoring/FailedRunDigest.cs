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
        foreach (var workspace in workspaces)
        {
            var covered = Math.Min(workspace.Count, maxRuns - listed);
            var summary = $"{Head(workspace)} workspace {baseUrl}/platform/tenants/{workspace.TenantId:D}";
            var segment = covered == workspace.Count ? $"{summary} {DetailLinks(workspace, baseUrl)}" : summary;
            var reserve = runs > listed + covered ? OverflowLine(runs - listed - covered, baseUrl).Length + 1 : 0;
            var available = PlatformAlertDelivery.MaximumBodyLength - body.Length - reserve - 1;
            if (segment.Length > available) segment = summary;
            if (segment.Length > available) segment = Head(workspace);
            if (segment.Length > available) break;
            body.Append(' ').Append(segment);
            listed += covered;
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

    private static string DetailLinks(Workspace workspace, string baseUrl) =>
        $"job {baseUrl}/tenants/{workspace.TenantId:D}/backup-jobs/{workspace.JobId:D} " +
        $"run {baseUrl}/tenants/{workspace.TenantId:D}/backup-runs/{workspace.RunId:D}";

    private static string Head(Workspace workspace) =>
        $"{Shorten(workspace.Name)}: {workspace.Count} failed{(Summary(workspace.Causes) is { } causes ? $" ({causes})" : string.Empty)}";

    private static string? Summary(IReadOnlyList<(string? TerminalReason, int Count)> causes)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (reason, count) in causes)
        {
            var text = CauseText(reason);
            counts[text] = counts.GetValueOrDefault(text) + count;
        }
        var named = counts.Where(pair => pair.Key != "other")
            .OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).Take(2).ToList();
        var other = counts.Values.Sum() - named.Sum(pair => pair.Value);
        if (other > 0) named.Add(new("other", other));
        return string.Join(", ", named.Select(pair => $"{pair.Key} {pair.Value}"));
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
