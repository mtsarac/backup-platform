using System.Security.Cryptography;
using BackupPlatform.Encryption;

namespace BackupPlatform.UnitTests.Encryption;

public sealed class RecoverySharesTests
{
    private static IEnumerable<int[]> Subsets(int total, int size)
    {
        var indexes = Enumerable.Range(0, total).ToArray();
        IEnumerable<int[]> Pick(int start, int remaining) =>
            remaining == 0
                ? [[]]
                : indexes.Skip(start).SelectMany((value, offset) => Pick(start + offset + 1, remaining - 1).Select(rest => (int[])[value, .. rest]));
        return Pick(0, size);
    }

    [Theory]
    [InlineData(3, 5)]
    [InlineData(2, 2)]
    [InlineData(2, 7)]
    [InlineData(4, 6)]
    [InlineData(5, 5)]
    [InlineData(10, 12)]
    public void EveryThresholdSubsetRecoversTheSecret(int threshold, int total)
    {
        var secret = RandomNumberGenerator.GetBytes(257);
        var shares = RecoveryShares.Split(secret, threshold, total);

        foreach (var subset in Subsets(total, threshold))
        {
            Assert.Equal(secret, RecoveryShares.Combine([.. subset.Select(i => shares[i])]));
        }

        foreach (var subset in Subsets(total, threshold - 1))
        {
            Assert.Throws<BpeShareException>(() => RecoveryShares.Combine([.. subset.Select(i => shares[i])]));
        }
    }

    [Fact]
    public void SurplusAndReorderedSharesRecoverTheSameSecret()
    {
        var secret = RandomNumberGenerator.GetBytes(64);
        var shares = RecoveryShares.Split(secret, 3, 5);

        Assert.Equal(secret, RecoveryShares.Combine([shares[4], shares[0], shares[2]]));
        Assert.Equal(secret, RecoveryShares.Combine([.. shares.Reverse()]));
    }

    [Theory]
    [InlineData(new byte[] { 0x00, 0x01, 0x02 })]
    [InlineData(new byte[] { 0x80, 0x7F, 0xFF })]
    [InlineData(new byte[] { 0x01, 0x00, 0x00, 0x00 })]
    public void BinaryEdgeCaseSecretsRoundTrip(byte[] secret)
    {
        var shares = RecoveryShares.Split(secret, 3, 5);

        Assert.Equal(secret, RecoveryShares.Combine([shares[0], shares[2], shares[4]]));
    }

    [Fact]
    public void SharesUseTheVersionedExtendedLibraryFormat()
    {
        var shares = RecoveryShares.Split(RandomNumberGenerator.GetBytes(40), 3, 5);

        Assert.Equal(5, shares.Count);
        Assert.All(shares, share =>
        {
            Assert.StartsWith(RecoveryShares.TextPrefix + "3/5:", share);
            var line = share[(RecoveryShares.TextPrefix.Length + "3/5:".Length)..];
            Assert.Equal(2, line.Count(character => character == '-'));
            Assert.All(line.Where(character => character != '-'), character => Assert.True(Uri.IsHexDigit(character)));
        });
    }

    [Fact]
    public void LegacySharesAreRefusedWithAnExplicitMessage()
    {
        var failure = Assert.Throws<BpeShareException>(() => RecoveryShares.Combine([RecoveryShares.LegacyTextPrefix + "AAAA", RecoveryShares.LegacyTextPrefix + "BBBB"]));

        Assert.Contains("no longer supported", failure.Message);
        Assert.Contains("Regenerate", failure.Message);
    }

    [Fact]
    public void GarbageAndEmptyInputAreRefused()
    {
        Assert.Throws<BpeShareException>(() => RecoveryShares.Combine([]));
        Assert.Throws<BpeShareException>(() => RecoveryShares.Combine(["hello", "world"]));
        Assert.Throws<BpeShareException>(() => RecoveryShares.Combine(["BPSHARE2:", "BPSHARE2:"]));
        Assert.Throws<BpeShareException>(() => RecoveryShares.Combine(["BPSHARE2:01-AA", "BPSHARE2:02-BB"]));
    }

    [Fact]
    public void ADuplicatedShareIsRefused()
    {
        var shares = RecoveryShares.Split(RandomNumberGenerator.GetBytes(40), 3, 5);

        var failure = Assert.Throws<BpeShareException>(() => RecoveryShares.Combine([shares[0], shares[0], shares[1]]));

        Assert.Contains("more than once", failure.Message);
    }

    [Fact]
    public void FewerThanTheRecordedThresholdIsRefusedBeforeReconstruction()
    {
        var shares = RecoveryShares.Split(RandomNumberGenerator.GetBytes(40), 3, 5);

        var failure = Assert.Throws<BpeShareException>(() => RecoveryShares.Combine([shares[0], shares[1]]));

        Assert.Contains("3 distinct shares are required but only 2 were supplied", failure.Message);
    }

    [Fact]
    public void SharesFromKitsWithDifferentThresholdsAreRefused()
    {
        var few = RecoveryShares.Split(RandomNumberGenerator.GetBytes(40), 2, 5);
        var many = RecoveryShares.Split(RandomNumberGenerator.GetBytes(40), 3, 5);

        var failure = Assert.Throws<BpeShareException>(() => RecoveryShares.Combine([few[0], many[1], many[2]]));

        Assert.Contains("different recovery kits", failure.Message);
    }

    [Fact]
    public void ManySharesRoundTrip()
    {
        var secret = RandomNumberGenerator.GetBytes(48);
        var shares = RecoveryShares.Split(secret, 3, 300);

        Assert.Equal(300, shares.Count);
        Assert.Equal(secret, RecoveryShares.Combine([shares[0], shares[150], shares[299]]));
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(6, 5)]
    public void InvalidParametersAreRejected(int threshold, int total) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => RecoveryShares.Split(new byte[8], threshold, total));

    [Fact]
    public void EmptySecretsAreRejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => RecoveryShares.Split([], 3, 5));
}
