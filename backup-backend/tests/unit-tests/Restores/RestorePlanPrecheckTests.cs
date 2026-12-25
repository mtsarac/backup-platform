using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Restores;

namespace BackupPlatform.UnitTests.Restores;

public sealed class RestorePlanPrecheckTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 5, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = T0.AddHours(5);
    private static readonly Guid Chain = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Family = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Fork = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    public void A_valid_plan_prechecks_with_ordered_parts_and_both_times()
    {
        var full = Member(NewId(), BackupTypes.Full, T0.AddMinutes(1), 100, 200);
        var log = Member(NewId(), BackupTypes.TransactionLog, T0.AddHours(1), 200, 300);
        var resolution = Resolve([full, log], T0.AddMinutes(30));

        var check = RestorePlanValidator.Check(resolution, [full, log]);

        Assert.Equal(RestorePlanCheckOutcome.Valid, check.Outcome);
        Assert.Null(check.Reason);
        Assert.Equal(T0.AddMinutes(30), check.Plan!.RequestedAt);
        Assert.Equal(T0.AddMinutes(30), check.Plan.EffectiveAt);
        Assert.Equal([full.ArtifactId, log.ArtifactId], check.Plan.Parts.Select(part => part.ArtifactId));
        Assert.Equal([1, 2], check.Plan.Parts.Select(part => part.Ordinal));
    }

    [Fact]
    public void A_target_after_coverage_fails_with_the_nearest_ranges_before_and_after()
    {
        var full = Member(NewId(), BackupTypes.Full, T0.AddMinutes(1), 100, 200);
        var log = Member(NewId(), BackupTypes.TransactionLog, T0.AddHours(1), 200, 300);
        var resolution = Resolve([full, log], T0.AddHours(3));

        var check = RestorePlanValidator.Check(resolution, [full, log]);

        Assert.Equal(RestorePlanCheckOutcome.Invalid, check.Outcome);
        Assert.Equal(RestorePointResolver.AfterCoverageReason, check.Reason);
        Assert.NotNull(check.NearestBefore);
        Assert.Equal(T0.AddHours(1), check.NearestBefore!.LatestAt);
    }

    [Fact]
    public void A_future_target_is_refused_and_never_clamped()
    {
        var full = Member(NewId(), BackupTypes.Full, T0.AddMinutes(1), 100, 200);
        var resolution = Resolve([full], Now.AddHours(1));

        var check = RestorePlanValidator.Check(resolution, [full]);

        Assert.Equal(RestorePlanCheckOutcome.Invalid, check.Outcome);
        Assert.Equal(RestorePointResolver.FutureReason, check.Reason);
        Assert.Null(check.Plan);
    }

    [Fact]
    public void A_target_inside_a_bulk_logged_log_is_refused_with_that_reason()
    {
        var full = Member(NewId(), BackupTypes.Full, T0.AddMinutes(1), 100, 200);
        var log = Member(NewId(), BackupTypes.TransactionLog, T0.AddHours(2), 200, 300, bulkLogged: true);
        var resolution = Resolve([full, log], T0.AddHours(1));

        var check = RestorePlanValidator.Check(resolution, [full, log]);

        Assert.Equal(RestorePlanCheckOutcome.Invalid, check.Outcome);
        Assert.Equal(RestorePointResolver.BulkLoggedReason, check.Reason);
    }

    [Fact]
    public void A_simple_recovery_model_on_a_log_part_is_refused_with_its_own_reason()
    {
        var full = Member(NewId(), BackupTypes.Full, T0.AddMinutes(1), 100, 200);
        var log = Member(NewId(), BackupTypes.TransactionLog, T0.AddHours(1), 200, 300, recoveryModel: "Simple");
        var resolution = Resolve([full, log], T0.AddMinutes(30));

        var check = RestorePlanValidator.Check(resolution, [full, log]);

        Assert.Equal(RestorePlanCheckOutcome.Invalid, check.Outcome);
        Assert.Equal(RestorePlanReasons.RecoveryModelDisallowed, check.Reason);
    }

    [Fact]
    public void A_target_server_older_than_the_anchor_is_refused_with_a_version_reason()
    {
        var full = Member(NewId(), BackupTypes.Full, T0.AddMinutes(1), 100, 200);
        var resolution = Resolve([full], T0.AddMinutes(1));

        var check = RestorePlanValidator.Check(resolution, [full], "Microsoft SQL Server 2022 (16.0.1000)", "15.0.2000");

        Assert.Equal(RestorePlanCheckOutcome.Invalid, check.Outcome);
        Assert.Equal(RestorePlanReasons.TargetVersionMismatch, check.Reason);
    }

    [Fact]
    public void An_equal_or_newer_target_server_is_accepted()
    {
        var full = Member(NewId(), BackupTypes.Full, T0.AddMinutes(1), 100, 200);
        var resolution = Resolve([full], T0.AddMinutes(1));

        Assert.Equal(RestorePlanCheckOutcome.Valid, RestorePlanValidator.Check(resolution, [full], "16.0.1000", "16.0.4100").Outcome);
        Assert.Equal(RestorePlanCheckOutcome.Valid, RestorePlanValidator.Check(resolution, [full], "16.0.1000", "17.0.1000").Outcome);
    }

    [Fact]
    public void A_missing_part_is_reported_as_missing()
    {
        var full = Member(NewId(), BackupTypes.Full, T0.AddMinutes(1), 100, 200);
        var log = Member(NewId(), BackupTypes.TransactionLog, T0.AddHours(1), 200, 300);
        var resolution = Resolve([full, log], T0.AddMinutes(30));

        var check = RestorePlanValidator.Check(resolution, [full]);

        Assert.Equal(RestorePlanCheckOutcome.Invalid, check.Outcome);
        Assert.Equal(RestorePlanReasons.MissingPart, check.Reason);
    }

    [Fact]
    public void An_unverified_part_is_reported_as_unverified()
    {
        var full = Member(NewId(), BackupTypes.Full, T0.AddMinutes(1), 100, 200);
        var log = Member(NewId(), BackupTypes.TransactionLog, T0.AddHours(1), 200, 300);
        var resolution = Resolve([full, log], T0.AddMinutes(30));

        var check = RestorePlanValidator.Check(resolution, [full, log with { IsRestorable = false }]);

        Assert.Equal(RestorePlanCheckOutcome.Invalid, check.Outcome);
        Assert.Equal(RestorePlanReasons.UnverifiedPart, check.Reason);
    }

    [Fact]
    public void An_out_of_order_log_is_reported_as_out_of_order()
    {
        var full = Member(NewId(), BackupTypes.Full, T0.AddMinutes(1), 100, 200);
        var log = Member(NewId(), BackupTypes.TransactionLog, T0.AddHours(1), 500, 600);
        var path = PathOf(full, log);
        var resolution = new RestorePointResolution([path], new(RestorePointTargetOutcome.Covered, T0.AddMinutes(30), T0.AddMinutes(30), Chain,
            path.Members, null, null, null));

        var check = RestorePlanValidator.Check(resolution, [full, log]);

        Assert.Equal(RestorePlanCheckOutcome.Invalid, check.Outcome);
        Assert.Equal(RestorePlanReasons.OutOfOrderPart, check.Reason);
    }

    [Fact]
    public void An_unchanged_plan_revalidates_as_valid()
    {
        var full = Member(NewId(), BackupTypes.Full, T0.AddMinutes(1), 100, 200);
        var log = Member(NewId(), BackupTypes.TransactionLog, T0.AddHours(1), 200, 300);
        var stored = RestorePlanValidator.Check(Resolve([full, log], T0.AddMinutes(30)), [full, log]).Plan!;

        var check = RestorePlanValidator.Revalidate(stored, Resolve([full, log], T0.AddMinutes(30)), [full, log]);

        Assert.Equal(RestorePlanCheckOutcome.Valid, check.Outcome);
        Assert.Same(stored, check.Plan);
    }

    [Fact]
    public void A_removed_member_revalidates_as_changed_with_a_member_removed_reason()
    {
        var full = Member(NewId(), BackupTypes.Full, T0.AddMinutes(1), 100, 200);
        var log = Member(NewId(), BackupTypes.TransactionLog, T0.AddHours(1), 200, 300);
        var stored = RestorePlanValidator.Check(Resolve([full, log], T0.AddMinutes(30)), [full, log]).Plan!;

        var check = RestorePlanValidator.Revalidate(stored, Resolve([full], T0.AddMinutes(30)), [full]);

        Assert.Equal(RestorePlanCheckOutcome.Changed, check.Outcome);
        Assert.Equal(RestorePlanReasons.MemberRemoved, check.Reason);
        Assert.True(check.RequiresConfirmation);
    }

    [Fact]
    public void A_newer_eligible_log_revalidates_as_changed_with_a_newer_log_reason()
    {
        var full = Member(NewId(), BackupTypes.Full, T0.AddMinutes(1), 100, 200);
        var log = Member(NewId(), BackupTypes.TransactionLog, T0.AddHours(1), 200, 300);
        var newer = Member(NewId(), BackupTypes.TransactionLog, T0.AddHours(2), 300, 400);
        var stored = RestorePlanValidator.Check(Resolve([full, log], T0.AddMinutes(30)), [full, log]).Plan!;

        var check = RestorePlanValidator.Revalidate(stored, Resolve([full, log, newer], T0.AddMinutes(30)), [full, log, newer]);

        Assert.Equal(RestorePlanCheckOutcome.Changed, check.Outcome);
        Assert.Equal(RestorePlanReasons.NewerLog, check.Reason);
        Assert.NotNull(check.Plan);
        Assert.NotEqual(stored.Identity, check.Plan!.Identity);
    }

    [Fact]
    public void A_recovery_model_is_required_only_for_log_backed_plans()
    {
        var full = Member(NewId(), BackupTypes.Full, T0.AddMinutes(1), 100, 200, recoveryModel: "Simple");
        var resolution = Resolve([full], T0.AddMinutes(1));

        Assert.Equal(RestorePlanCheckOutcome.Valid, RestorePlanValidator.Check(resolution, [full]).Outcome);
    }

    [Fact]
    public void A_version_is_read_from_the_engine_and_the_server_text()
    {
        Assert.Equal(16, RestorePlanValidator.MajorVersion("Microsoft SQL Server 2022 (16.0.1000)"));
        Assert.Equal(15, RestorePlanValidator.MajorVersion("15.00.2000.5"));
        Assert.Null(RestorePlanValidator.MajorVersion(null));
        Assert.Null(RestorePlanValidator.MajorVersion("unknown"));
    }

    [Fact]
    public void The_precheck_outcome_serializes_as_a_string_for_the_contract()
    {
        var view = new BackupPlatform.Application.Restores.RestorePlanPrecheckView(null, RestorePlanCheckOutcome.Valid, null, null, null, null, null, null, [], null, null, false);

        var json = System.Text.Json.JsonSerializer.Serialize(view, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

        Assert.Contains("\"outcome\":\"Valid\"", json);
    }


    [Fact]
    public void A_differential_part_advances_coverage_for_the_following_log()
    {
        var full = Member(NewId(), BackupTypes.Full, T0.AddMinutes(1), 100, 200);
        var differential = Member(NewId(), BackupTypes.Differential, T0.AddMinutes(10), 100, 250);
        var log = Member(NewId(), BackupTypes.TransactionLog, T0.AddHours(1), 250, 300);
        var resolution = Resolve([full, differential, log], T0.AddMinutes(30));

        var check = RestorePlanValidator.Check(resolution, [full, differential, log]);

        Assert.Equal(RestorePlanCheckOutcome.Valid, check.Outcome);
        Assert.Null(check.Reason);
        Assert.Equal([BackupTypes.Full, BackupTypes.Differential, BackupTypes.TransactionLog], check.Plan!.Parts.Select(part => part.BackupType));
    }
    private static Guid NewId() => Guid.NewGuid();

    private static RestoreChainMember Member(Guid id, string type, DateTimeOffset at, decimal first, decimal last, bool bulkLogged = false,
        string recoveryModel = "Full") => new()
    {
        ArtifactId = id,
        ChainId = Chain,
        AnchorArtifactId = Guid.Empty,
        DatabaseName = "Database",
        DatabaseFamilyId = Family,
        BackupType = type,
        FirstLsn = first,
        LastLsn = last,
        DifferentialBaseLsn = type == BackupTypes.Differential ? 100 : null,
        RecoveryForkId = Fork,
        BackupFinishedAt = at,
        LastValidRestoreTime = at,
        HasBulkLoggedData = bulkLogged,
        RecoveryModel = recoveryModel
    };

    private static RestorePointResolution Resolve(IReadOnlyList<RestoreChainMember> members, DateTimeOffset at) =>
        RestorePointResolver.Resolve(members, at, Now);

    private static RestorePointPath PathOf(params RestoreChainMember[] members)
    {
        var ordered = members.OrderBy(member => member.BackupFinishedAt).ToArray();
        var parts = ordered.Select((member, index) => new RestorePointMember(member.ArtifactId, member.BackupType, index + 1, member.ProvenThrough,
            member.FirstLsn, member.LastLsn, member.LastValidRestoreTime, member.HasBulkLoggedData, member.RecoveryModel)).ToArray();
        return new(Chain, ordered[0].ArtifactId, "Database", Family, RestorePointPathKind.LogBacked, ordered[0].BackupFinishedAt,
            parts[^1].At, false, parts.Length, null, parts, [new(parts[0].ArtifactId, parts[0].BackupType, parts[0].At)], []) {
            Ranges = [new(ordered[0].BackupFinishedAt, parts[^1].At)] };
    }
}
