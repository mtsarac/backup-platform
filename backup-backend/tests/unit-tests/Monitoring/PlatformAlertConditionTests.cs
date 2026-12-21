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

        Assert.Equal(PlatformAlertDecision.None, condition.ObserveResolved(recoveryAdmitted: false, Start.AddHours(1)));
        Assert.False(condition.IsActive);
        Assert.Equal("area:1:capacity#1.recovered", condition.EventKey(PlatformAlertDecision.Recover));
    }

    [Fact]
    public void Clearing_a_notified_condition_sends_one_recovery()
    {
        var condition = New();
        condition.ObserveActive(Critical, admitted: true, Reminder, Start);

        Assert.Equal(PlatformAlertDecision.Recover, condition.ObserveResolved(recoveryAdmitted: true, Start.AddHours(1)));
        Assert.Equal(PlatformAlertDecision.None, condition.ObserveResolved(recoveryAdmitted: true, Start.AddHours(2)));
    }

    [Fact]
    public void Clearing_a_warning_that_was_never_notified_sends_nothing()
    {
        var condition = New();
        condition.ObserveActive(Warning, admitted: false, Reminder, Start);

        Assert.Equal(PlatformAlertDecision.None, condition.ObserveResolved(recoveryAdmitted: true, Start.AddHours(1)));
    }

    [Fact]
    public void A_new_activation_gets_a_new_event_key()
    {
        var condition = New();
        condition.ObserveActive(Critical, admitted: true, Reminder, Start);
        condition.ObserveResolved(recoveryAdmitted: true, Start.AddHours(1));

        Assert.Equal(PlatformAlertDecision.Raise, condition.ObserveActive(Critical, admitted: true, Reminder, Start.AddHours(2)));
        Assert.Equal("area:1:capacity#2.1", condition.EventKey(PlatformAlertDecision.Raise));
    }
}
