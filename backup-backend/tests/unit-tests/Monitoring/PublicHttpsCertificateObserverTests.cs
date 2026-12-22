using BackupPlatform.Api.Monitoring;

namespace BackupPlatform.UnitTests.Monitoring;

public sealed class PublicHttpsCertificateObserverTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Warning = TimeSpan.FromDays(14);

    [Theory]
    [InlineData(30, PublicHttpsCertificateStates.Valid)]
    [InlineData(15, PublicHttpsCertificateStates.Valid)]
    [InlineData(14, PublicHttpsCertificateStates.Expiring)]
    [InlineData(1, PublicHttpsCertificateStates.Expiring)]
    [InlineData(0, PublicHttpsCertificateStates.Expired)]
    [InlineData(-1, PublicHttpsCertificateStates.Expired)]
    public void A_received_certificate_is_classified_by_its_expiry_against_the_warning_window(int days, string expected) =>
        Assert.Equal(expected, PublicHttpsCertificateObserver.Classify(true, Now.AddDays(days), true, Now, Warning));

    [Fact]
    public void A_certificate_with_an_unreadable_expiry_is_unknown() =>
        Assert.Equal(PublicHttpsCertificateStates.Unknown, PublicHttpsCertificateObserver.Classify(true, null, true, Now, Warning));

    [Fact]
    public void No_certificate_is_unreachable() =>
        Assert.Equal(PublicHttpsCertificateStates.Unreachable, PublicHttpsCertificateObserver.Classify(false, null, false, Now, Warning));

    [Fact]
    public void An_untrusted_certificate_is_never_valid_or_expiring()
    {
        Assert.Equal(PublicHttpsCertificateStates.Unreachable, PublicHttpsCertificateObserver.Classify(true, Now.AddDays(30), false, Now, Warning));
        Assert.Equal(PublicHttpsCertificateStates.Expired, PublicHttpsCertificateObserver.Classify(true, Now.AddDays(-1), false, Now, Warning));
    }

    [Fact]
    public void The_warning_boundary_follows_the_configured_window()
    {
        var expiresAt = Now.AddDays(7);
        Assert.Equal(PublicHttpsCertificateStates.Expiring, PublicHttpsCertificateObserver.Classify(true, expiresAt, true, Now, TimeSpan.FromDays(7)));
        Assert.Equal(PublicHttpsCertificateStates.Valid, PublicHttpsCertificateObserver.Classify(true, expiresAt, true, Now, TimeSpan.FromDays(6)));
    }

    [Fact]
    public void Public_https_settings_have_documented_defaults_and_reject_bad_values()
    {
        var options = new MonitoringOptions();
        Assert.Null(options.PublicHttps.EndpointUri);
        Assert.Equal(10, options.PublicHttps.TimeoutSeconds);
        Assert.Equal(14, options.PublicHttps.WarningDays);
        options.ThrowIfInvalid();

        options.PublicHttps.Endpoint = "http://public.example.com";
        Assert.Throws<InvalidOperationException>(options.ThrowIfInvalid);

        options.PublicHttps.Endpoint = "https://public.example.com";
        options.ThrowIfInvalid();

        options.PublicHttps.TimeoutSeconds = 0;
        Assert.Throws<InvalidOperationException>(options.ThrowIfInvalid);

        options.PublicHttps.TimeoutSeconds = 10;
        options.PublicHttps.WarningDays = -1;
        Assert.Throws<InvalidOperationException>(options.ThrowIfInvalid);
    }
}
