using BackupPlatform.Api.Observability;

namespace BackupPlatform.UnitTests.Observability;

public sealed class MetricsOptionsTests
{
    [Fact]
    public void Metrics_are_disabled_by_default_and_need_no_other_setting()
    {
        var options = new MetricsOptions();
        Assert.False(options.Enabled);
        Assert.Empty(options.Validate());
    }

    [Fact]
    public void Disabled_metrics_ignore_a_token_or_listener()
    {
        var options = new MetricsOptions { Enabled = false, Token = null, Listener = "http://8.8.8.8:9464" };
        Assert.Empty(options.Validate());
    }

    [Fact]
    public void An_enabled_ordinary_listener_requires_a_token()
    {
        var options = new MetricsOptions { Enabled = true };
        var problem = Assert.Single(options.Validate());
        Assert.Contains("Metrics:Token", problem);
        options.Token = "a-long-random-token";
        Assert.Empty(options.Validate());
    }

    [Fact]
    public void An_isolated_listener_needs_no_token()
    {
        var options = new MetricsOptions { Enabled = true, Listener = "http://127.0.0.1:9464" };
        Assert.Empty(options.Validate());
    }

    [Theory]
    [InlineData("http://127.0.0.1:9464")]
    [InlineData("http://localhost:9464")]
    [InlineData("http://[::1]:9464")]
    [InlineData("http://10.1.2.3:9464")]
    [InlineData("http://172.16.0.9:9464")]
    [InlineData("http://192.168.1.5:9464")]
    [InlineData("http://169.254.10.20:9464")]
    [InlineData("http://[fd00::12]:9464")]
    [InlineData("http://[fe80::1]:9464")]
    public void Loopback_and_private_listener_addresses_are_accepted(string listener)
    {
        var options = new MetricsOptions { Enabled = true, Listener = listener };
        Assert.Empty(options.Validate());
    }

    [Theory]
    [InlineData("http://8.8.8.8:9464")]
    [InlineData("http://0.0.0.0:9464")]
    [InlineData("http://[::]:9464")]
    [InlineData("http://example.com:9464")]
    [InlineData("https://public.example.com/metrics")]
    [InlineData("http://127.0.0.1:9464/metrics")]
    [InlineData("http://127.0.0.1:9464?x=1")]
    [InlineData("http://user:secret@127.0.0.1:9464")]
    [InlineData("not-a-url")]
    [InlineData("ftp://127.0.0.1:9464")]
    public void Public_malformed_or_non_listener_addresses_are_rejected(string listener)
    {
        var options = new MetricsOptions { Enabled = true, Listener = listener };
        Assert.Single(options.Validate());
    }
}
