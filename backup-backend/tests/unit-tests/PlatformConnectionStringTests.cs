using BackupPlatform.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace BackupPlatform.UnitTests;

public sealed class PlatformConnectionStringTests
{
    [Theory]
    [InlineData("Host=db;Username=u;Password=p;SSL Mode=Require", SslMode.Require)]
    [InlineData("Host=db;Username=u;Password=p;SSL Mode=Disable", SslMode.Disable)]
    public void DisablesGssEncryptionWhileKeepingSslMode(string connectionString, SslMode sslMode)
    {
        var normalized = new NpgsqlConnectionStringBuilder(PlatformConnectionString.WithPlatformDefaults(connectionString));
        Assert.Equal(GssEncryptionMode.Disable, normalized.GssEncryptionMode);
        Assert.Equal(sslMode, normalized.SslMode);
    }

    [Theory]
    [InlineData("GSS Encryption Mode=Prefer", GssEncryptionMode.Prefer)]
    [InlineData("gss encryption mode=Require", GssEncryptionMode.Require)]
    [InlineData("GssEncryptionMode=Require", GssEncryptionMode.Require)]
    [InlineData("GssEncryptionMode=Prefer", GssEncryptionMode.Prefer)]
    [InlineData("GssEncryptionMode=Disable", GssEncryptionMode.Disable)]
    public void ExplicitGssEncryptionModeWins(string setting, GssEncryptionMode mode)
    {
        var normalized = new NpgsqlConnectionStringBuilder(PlatformConnectionString.WithPlatformDefaults($"Host=db;{setting}"));
        Assert.Equal(mode, normalized.GssEncryptionMode);
    }

    [Fact]
    public void RemovesMultiplexingOptions()
    {
        var normalized = PlatformConnectionString.WithPlatformDefaults("Host=db;Multiplexing=true;WriteCoalescingBufferThresholdBytes=1024");
        Assert.DoesNotContain("Multiplexing", normalized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("WriteCoalescingBufferThresholdBytes", normalized, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(GssEncryptionMode.Disable, new NpgsqlConnectionStringBuilder(normalized).GssEncryptionMode);
    }

    [Fact]
    public void ResolveRuntimeAppliesTheNormalizedConnectionString()
    {
        var variable = PlatformConnectionString.RuntimeVariable;
        var previous = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, "Host=db;SSL Mode=VerifyFull");
            var configuration = new ConfigurationBuilder().Build();
            var normalized = new NpgsqlConnectionStringBuilder(PlatformConnectionString.ResolveRuntime(configuration));
            Assert.Equal(GssEncryptionMode.Disable, normalized.GssEncryptionMode);
            Assert.Equal(SslMode.VerifyFull, normalized.SslMode);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }
}
