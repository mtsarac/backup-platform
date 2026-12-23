using BackupPlatform.Api.Monitoring;

namespace BackupPlatform.UnitTests.Monitoring;

public sealed class CertificateStatusTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Warning = TimeSpan.FromDays(7);

    [Theory]
    [InlineData(30, CertificateStates.Valid)]
    [InlineData(8, CertificateStates.Valid)]
    [InlineData(7, CertificateStates.Expiring)]
    [InlineData(1, CertificateStates.Expiring)]
    [InlineData(0, CertificateStates.Expired)]
    [InlineData(-1, CertificateStates.Expired)]
    public void An_expiry_is_classified_against_the_warning_window(int days, string expected) =>
        Assert.Equal(expected, CertificateStatus.State(Now.AddDays(days), Now, Warning));

    [Fact]
    public void A_nullable_expiry_is_unknown_and_never_valid()
    {
        Assert.Equal(CertificateStates.Unknown, CertificateStatus.State(null, Now, Warning));
        Assert.NotEqual(CertificateStates.Valid, CertificateStatus.State(null, Now, TimeSpan.Zero));
    }

    [Theory]
    [InlineData(1, 2, 3, CertificateStates.Expired)]
    [InlineData(0, 2, 3, CertificateStates.Expiring)]
    [InlineData(0, 0, 3, CertificateStates.Unknown)]
    [InlineData(0, 0, 0, CertificateStates.Valid)]
    public void A_source_state_reports_its_worst_case(int expired, int expiring, int unknown, string expected) =>
        Assert.Equal(expected, CertificateStatus.AggregateState(expired, expiring, unknown));

    [Fact]
    public void Days_remaining_rounds_down_and_is_absent_for_an_unknown_expiry()
    {
        Assert.Equal(6, CertificateStatus.DaysRemaining(Now.AddDays(7).AddHours(-1), Now));
        Assert.Equal(-1, CertificateStatus.DaysRemaining(Now.AddHours(-1), Now));
        Assert.Null(CertificateStatus.DaysRemaining(null, Now));
    }

    [Fact]
    public void Certificate_warning_thresholds_have_documented_defaults_and_reject_bad_values()
    {
        var options = new MonitoringOptions();
        Assert.Equal(7, options.AgentCertificateWarningDays);
        Assert.Equal(30, options.IssuerCertificateWarningDays);
        Assert.Equal(TimeSpan.FromDays(7), options.AgentCertificateWarning);
        Assert.Equal(TimeSpan.FromDays(30), options.IssuerCertificateWarning);
        options.ThrowIfInvalid();

        options.AgentCertificateWarningDays = -1;
        Assert.Throws<InvalidOperationException>(options.ThrowIfInvalid);

        options.AgentCertificateWarningDays = 7;
        options.IssuerCertificateWarningDays = 4000;
        Assert.Throws<InvalidOperationException>(options.ThrowIfInvalid);
    }
}
