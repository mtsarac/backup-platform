using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Domain.Notifications;

namespace BackupPlatform.UnitTests.Monitoring;

public sealed class PlatformAlertConditionTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Reminder = TimeSpan.FromHours(24);
    private static readonly PlatformAlertObservation Critical = new(
        "area:1:capacity", PlatformAlertKind.AreaCapacity, "storage_area", Guid.NewGuid(), "central", NotificationSeverity.Critical, true, "Storage area is nearly full", "body");
    private static readonly PlatformAlertObservation Warning = Critical with { Severity = NotificationSeverity.Warning };
    private static readonly PlatformAlertObservation Resolved = Critical with { IsActive = false, Severity = NotificationSeverity.Info };

    private static PlatformAlertCondition New() =>
        new(Guid.NewGuid(), Critical.Key, Critical.Kind, Critical.SubjectKind, Critical.SubjectId, Critical.Subject, Start);

    [Fact]
    public void A_steady_condition_raises_once_and_reminds_once_per_interval()
    {
        var condition = New();

        Assert.Equal(PlatformAlertDecision.Raise, condition.ObserveActive(Critical, admitted: true, Reminder, Start));
        Assert.Equal("area:1:capacity#1.1", condition.EventKey(PlatformAlertDecision.Raise));
        Assert.Equal(PlatformAlertDecision.None, condition.ObserveActive(Critical, admitted: true, Reminder, Start.AddHours(23)));
        Assert.Equal(PlatformAlertDecision.Remind, condition.ObserveActive(Critical, admitted: true, Reminder, Start.AddHours(24)));
        Assert.Equal("area:1:capacity#1.2", condition.EventKey(PlatformAlertDecision.Remind));
        Assert.Equal(PlatformAlertDecision.None, condition.ObserveActive(Critical, admitted: true, Reminder, Start.AddHours(25)));
    }

    [Fact]
    public void A_warning_is_observed_but_never_notified()
    {
        var condition = New();

        Assert.Equal(PlatformAlertDecision.None, condition.ObserveActive(Warning, admitted: false, Reminder, Start));
        Assert.True(condition.IsActive);
        Assert.Null(condition.LastNotifiedAt);
    }

    [Fact]
    public void A_warning_that_becomes_critical_raises_then_reminds()
    {
        var condition = New();
        condition.ObserveActive(Warning, admitted: false, Reminder, Start);

        Assert.Equal(PlatformAlertDecision.Raise, condition.ObserveActive(Critical, admitted: true, Reminder, Start.AddMinutes(5)));
        Assert.Equal(PlatformAlertDecision.None, condition.ObserveActive(Critical, admitted: true, Reminder, Start.AddHours(6)));
    }

    [Fact]
    public void Clearing_a_notified_condition_recovers_only_when_admitted()
    {
        var condition = New();
        condition.ObserveActive(Critical, admitted: true, Reminder, Start);

        Assert.Equal(PlatformAlertDecision.None, condition.ObserveResolved(recoveryAdmitted: false, count: 0, Start.AddHours(1)));
        Assert.False(condition.IsActive);
        Assert.Equal("area:1:capacity#1.recovered", condition.EventKey(PlatformAlertDecision.Recover));
    }

    [Fact]
    public void Clearing_a_notified_condition_sends_one_recovery()
    {
        var condition = New();
        condition.ObserveActive(Critical, admitted: true, Reminder, Start);

        Assert.Equal(PlatformAlertDecision.Recover, condition.ObserveResolved(recoveryAdmitted: true, count: 0, Start.AddHours(1)));
        Assert.Equal(PlatformAlertDecision.None, condition.ObserveResolved(recoveryAdmitted: true, count: 0, Start.AddHours(2)));
    }

    [Fact]
    public void Clearing_a_warning_that_was_never_notified_sends_nothing()
    {
        var condition = New();
        condition.ObserveActive(Warning, admitted: false, Reminder, Start);

        Assert.Equal(PlatformAlertDecision.None, condition.ObserveResolved(recoveryAdmitted: true, count: 0, Start.AddHours(1)));
    }

    [Fact]
    public void A_new_activation_gets_a_new_event_key()
    {
        var condition = New();
        condition.ObserveActive(Critical, admitted: true, Reminder, Start);
        condition.ObserveResolved(recoveryAdmitted: true, count: 0, Start.AddHours(1));

        Assert.Equal(PlatformAlertDecision.Raise, condition.ObserveActive(Critical, admitted: true, Reminder, Start.AddHours(2)));
        Assert.Equal("area:1:capacity#2.1", condition.EventKey(PlatformAlertDecision.Raise));
    }

    [Fact]
    public void A_warning_is_sent_once_and_reminds_only_while_critical()
    {
        var condition = New();

        Assert.Equal(PlatformAlertDecision.Raise, condition.ObserveActive(Warning, admitted: true, Reminder, Start));
        Assert.Equal(PlatformAlertDecision.None, condition.ObserveActive(Warning, admitted: true, Reminder, Start.AddDays(2)));
        Assert.Equal(PlatformAlertDecision.Raise, condition.ObserveActive(Critical, admitted: true, Reminder, Start.AddDays(2).AddMinutes(1)));
        Assert.Equal(PlatformAlertDecision.Remind, condition.ObserveActive(Critical, admitted: true, Reminder, Start.AddDays(3).AddMinutes(2)));
    }

    [Fact]
    public void A_higher_count_sends_at_most_hourly_and_a_lower_count_sends_nothing()
    {
        var condition = New();

        Assert.Equal(PlatformAlertDecision.Raise, condition.ObserveActive(Critical with { Count = 5 }, admitted: true, TimeSpan.Zero, Start));
        Assert.Equal(PlatformAlertDecision.None, condition.ObserveActive(Critical with { Count = 6 }, admitted: true, TimeSpan.Zero, Start.AddMinutes(30)));
        Assert.Equal(PlatformAlertDecision.Raise, condition.ObserveActive(Critical with { Count = 6 }, admitted: true, TimeSpan.Zero, Start.AddMinutes(61)));
        Assert.Equal(PlatformAlertDecision.None, condition.ObserveActive(Critical with { Count = 2 }, admitted: true, TimeSpan.Zero, Start.AddHours(3)));
    }

    [Fact]
    public void An_aggregate_condition_closes_only_at_zero()
    {
        var condition = New();
        condition.ObserveActive(Critical with { Count = 3 }, admitted: true, Reminder, Start);

        Assert.Equal(PlatformAlertDecision.None, condition.ObserveResolved(recoveryAdmitted: true, count: 2, Start.AddHours(1)));
        Assert.True(condition.IsActive);
        Assert.Equal(PlatformAlertDecision.Recover, condition.ObserveResolved(recoveryAdmitted: true, count: 0, Start.AddHours(2)));
    }

    [Fact]
    public void A_fall_invalidates_a_pending_increase_and_a_later_rise_sends()
    {
        var condition = New();

        Assert.Equal(PlatformAlertDecision.Raise, condition.ObserveActive(Critical with { Count = 1 }, admitted: true, TimeSpan.Zero, Start));
        Assert.Equal(PlatformAlertDecision.None, condition.ObserveActive(Critical with { Count = 3 }, admitted: true, TimeSpan.Zero, Start.AddMinutes(30)));
        Assert.Equal(PlatformAlertDecision.None, condition.ObserveActive(Critical with { Count = 2 }, admitted: true, TimeSpan.Zero, Start.AddMinutes(61)));
        Assert.Equal(PlatformAlertDecision.Raise, condition.ObserveActive(Critical with { Count = 3 }, admitted: true, TimeSpan.Zero, Start.AddMinutes(90)));
    }

    [Fact]
    public void A_later_rise_after_a_fall_sends_once_the_hour_passed()
    {
        var condition = New();

        Assert.Equal(PlatformAlertDecision.Raise, condition.ObserveActive(Critical with { Count = 5 }, admitted: true, TimeSpan.Zero, Start));
        Assert.Equal(PlatformAlertDecision.None, condition.ObserveActive(Critical with { Count = 2 }, admitted: true, TimeSpan.Zero, Start.AddMinutes(10)));
        Assert.Equal(PlatformAlertDecision.Raise, condition.ObserveActive(Critical with { Count = 3 }, admitted: true, TimeSpan.Zero, Start.AddMinutes(61)));
    }

    [Fact]
    public void A_growing_certificate_warning_is_sent_once()
    {
        var condition = New();

        Assert.Equal(PlatformAlertDecision.Raise, condition.ObserveActive(Warning with { Count = 1 }, admitted: true, Reminder, Start));
        Assert.Equal(PlatformAlertDecision.None, condition.ObserveActive(Warning with { Count = 4 }, admitted: true, Reminder, Start.AddHours(2)));
    }

    [Fact]
    public void A_rise_held_back_by_the_hour_is_not_lost_when_the_number_falls_once()
    {
        var condition = New();

        Assert.Equal(PlatformAlertDecision.Raise, condition.ObserveActive(Critical with { Count = 1 }, admitted: true, TimeSpan.Zero, Start));
        Assert.Equal(PlatformAlertDecision.None, condition.ObserveActive(Critical with { Count = 50 }, admitted: true, TimeSpan.Zero, Start.AddMinutes(10)));
        Assert.Equal(PlatformAlertDecision.None, condition.ObserveActive(Critical with { Count = 49 }, admitted: true, TimeSpan.Zero, Start.AddMinutes(20)));
        Assert.Equal(PlatformAlertDecision.Raise, condition.ObserveActive(Critical with { Count = 50 }, admitted: true, TimeSpan.Zero, Start.AddMinutes(61)));
    }
}
