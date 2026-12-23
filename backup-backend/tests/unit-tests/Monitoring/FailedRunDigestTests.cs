using BackupPlatform.Api.Monitoring;
using BackupPlatform.Application.Monitoring;
using BackupPlatform.Domain.Monitoring;

namespace BackupPlatform.UnitTests.Monitoring;

public sealed class FailedRunDigestTests
{
    private static readonly Guid Acme = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Beta = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Job = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Run = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private const string Base = "https://backup.example.com";

    private static FailedRunDigestWorkspace Workspace(Guid tenant, string name, int count) =>
        new(tenant, name, count, Job, Run, DateTimeOffset.UnixEpoch);

    private static FailedRunDigestCause Cause(Guid tenant, string? reason, int count) =>
        new(tenant, reason, count);

    [Fact]
    public void Groups_by_workspace_largest_first_and_names_the_two_most_frequent_causes()
    {
        var content = FailedRunDigest.Build(
            [Workspace(Beta, "Beta", 2), Workspace(Acme, "Acme", 5)],
            [Cause(Beta, "SqlBackupFailed", 2), Cause(Acme, "StorageUnavailable", 3), Cause(Acme, "AuthenticationFailed", 2)],
            maxRuns: 50, Base);

        Assert.NotNull(content);
        Assert.Equal(7, content.Runs);
        Assert.Equal(2, content.Workspaces);
        Assert.Equal(7, content.ListedRuns);
        Assert.Equal("Backup failures: 7 runs", content.Title);
        Assert.StartsWith("7 backup runs failed in 2 workspaces.", content.Body);
        Assert.Contains("Acme: 5 failed (backup storage was temporarily unavailable 3, database credentials were rejected 2)", content.Body);
        Assert.Contains("Beta: 2 failed (backup could not be completed 2)", content.Body);
        Assert.True(content.Body.IndexOf("Acme", StringComparison.Ordinal) < content.Body.IndexOf("Beta", StringComparison.Ordinal));
        Assert.Contains($"workspace {Base}/platform/tenants/{Acme:D}", content.Body);
        Assert.Contains($"job {Base}/tenants/{Acme:D}/backup-jobs/{Job:D}", content.Body);
        Assert.Contains($"run {Base}/tenants/{Acme:D}/backup-runs/{Run:D}", content.Body);
    }

    [Fact]
    public void Only_the_two_largest_causes_are_named_and_the_rest_is_other()
    {
        var content = FailedRunDigest.Build(
            [Workspace(Acme, "Acme", 6)],
            [Cause(Acme, "StorageUnavailable", 3), Cause(Acme, "AuthenticationFailed", 2), Cause(Acme, "OperationTimedOut", 1)],
            maxRuns: 50, Base);

        Assert.NotNull(content);
        Assert.Contains("Acme: 6 failed (backup storage was temporarily unavailable 3, database credentials were rejected 2, other 1)", content.Body);
    }

    [Fact]
    public void An_unknown_or_missing_failure_code_is_other()
    {
        var content = FailedRunDigest.Build(
            [Workspace(Acme, "Acme", 3)],
            [Cause(Acme, "NotACode", 2), Cause(Acme, null, 1)],
            maxRuns: 50, Base);

        Assert.NotNull(content);
        Assert.Contains("Acme: 3 failed (other 3)", content.Body);
    }

    [Fact]
    public void The_run_cap_moves_the_rest_into_one_overflow_line_with_the_audit_link()
    {
        var workspaces = Enumerable.Range(0, 10)
            .Select(index => Workspace(Guid.NewGuid(), $"Workspace {index}", 10)).ToList();

        var content = FailedRunDigest.Build(workspaces, [], maxRuns: 30, Base);

        Assert.NotNull(content);
        Assert.Equal(100, content.Runs);
        Assert.Equal(30, content.ListedRuns);
        Assert.StartsWith("100 backup runs failed in 10 workspaces.", content.Body);
        Assert.Contains("Workspace 2: 10 failed", content.Body);
        Assert.DoesNotContain("Workspace 3:", content.Body);
        Assert.Contains($"and 70 more: {Base}/platform/audit", content.Body);
    }

    [Fact]
    public void The_body_never_exceeds_the_delivery_limit_and_the_total_stays_in_the_first_line()
    {
        var workspaces = Enumerable.Range(0, 40)
            .Select(index => Workspace(Guid.NewGuid(), new string((char)('a' + index % 26), 100), 1)).ToList();

        var content = FailedRunDigest.Build(workspaces, [], maxRuns: 50, Base);

        Assert.NotNull(content);
        Assert.Equal(40, content.Runs);
        Assert.True(content.ListedRuns < 40);
        Assert.True(content.Body.Length <= PlatformAlertDelivery.MaximumBodyLength, $"body was {content.Body.Length} characters");
        Assert.StartsWith("40 backup runs failed in 40 workspaces.", content.Body);
        Assert.Contains($"and {40 - content.ListedRuns} more: {Base}/platform/audit", content.Body);
    }

    [Fact]
    public void No_failed_run_produces_no_message()
    {
        Assert.Null(FailedRunDigest.Build([], [], maxRuns: 50, Base));
    }

    [Fact]
    public void Without_a_public_base_url_the_paths_stay_relative_and_readable()
    {
        var content = FailedRunDigest.Build([Workspace(Acme, "Acme", 1)], [], maxRuns: 50, publicBaseUrl: null);

        Assert.NotNull(content);
        Assert.Contains($"workspace /platform/tenants/{Acme:D}", content.Body);
    }

    [Fact]
    public void One_failed_run_reads_in_the_singular()
    {
        var content = FailedRunDigest.Build([Workspace(Acme, "Acme", 1)], [], maxRuns: 50, Base);

        Assert.NotNull(content);
        Assert.Equal("Backup failures: 1 run", content.Title);
        Assert.StartsWith("1 backup run failed in 1 workspace.", content.Body);
    }
}
