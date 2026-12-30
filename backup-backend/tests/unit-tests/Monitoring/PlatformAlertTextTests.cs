using System.Reflection;
using System.Text.RegularExpressions;
using BackupPlatform.Api.Monitoring;
using BackupPlatform.Application.Monitoring;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Notifications;

namespace BackupPlatform.UnitTests.Monitoring;

public sealed class PlatformAlertTextTests
{
    private const string Base = "https://backup.example.com";
    private static readonly Guid Area = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly DateTimeOffset Expiry = new(2027, 1, 5, 0, 0, 0, TimeSpan.Zero);

    private static readonly string[] Sources =
        [CertificateSources.AgentMtls, CertificateSources.Issuer, CertificateSources.Credential, PublicHttpsCertificateObserver.Source];

    private static readonly string[] States =
        [CertificateStates.Valid, CertificateStates.Expiring, CertificateStates.Expired, CertificateStates.Unreachable, CertificateStates.Unknown, CertificateStates.Unusable];

    private static SystemStatusArea StorageArea(string state, long? free = 12_400_000_000, long? total = 500_000_000_000) =>
        new(Area, "Merkez", true, false, state, new SystemStatusAreaCapacity(total, null, free, 0, 0, true, null));

    private static SystemStatusCertificate Certificate(string source, string state) =>
        new(source, state, source == PublicHttpsCertificateObserver.Source ? "backup.example.com" : "Agent mTLS certificates",
            Expiry, 11, 14, "2 agent certificates have an unknown expiry.", 2);

    private static StoppedDeletionCounts Stopped(int copies, int retryable) =>
        new(copies, copies == 0 ? 0 : 4, retryable, copies == 0 ? [] :
        [
            new(Guid.NewGuid(), "Globex", 3), new(Guid.NewGuid(), "Contoso", 2), new(Guid.NewGuid(), "Acme", 1), new(Guid.NewGuid(), "Initech", 1)
        ]);

    private static IReadOnlyList<PlatformAlertObservation> Everything(string? baseUrl = Base) =>
        PlatformAlertEvaluator.Evaluate(
            [StorageArea(StorageCapacityStatus.Critical), StorageArea(StorageCapacityStatus.Warning), StorageArea(StorageCapacityStatus.CapacityUnavailable, null, null), StorageArea(StorageCapacityStatus.Available)],
            3,
            Sources.SelectMany(source => States.Select(state => Certificate(source, state))).ToList(),
            Stopped(7, 5), baseUrl);

    private static void AssertPlain(string text)
    {
        Assert.False(string.IsNullOrWhiteSpace(text));
        var words = Regex.Replace(text, @"https?://\S+", string.Empty);
        Assert.DoesNotMatch(@"(?i)\bagents?\b|\bmtls\b|\bbytes?\b|\bbayt\b|unknown date|CapacityUnavailable|certificate_|agent_", words);
        Assert.DoesNotMatch(@"\d{7,}", words);
        Assert.DoesNotMatch(@"[0-9a-f]{8}-[0-9a-f]{4}-", words);
        Assert.DoesNotContain(text, char.IsControl);
    }

    [Fact]
    public void Every_alert_kind_has_a_plain_title_and_text()
    {
        var observations = Everything();
        Assert.Equal(Enum.GetValues<PlatformAlertKind>().Order(), observations.Select(item => item.Kind).Distinct().Order());
        foreach (var observation in observations)
        {
            AssertPlain(observation.Title);
            AssertPlain(observation.Body);
            Assert.Contains(Base + "/platform", observation.Body);
            Assert.True(observation.Title.Length <= PlatformAlertDelivery.MaximumSubjectLength);
            Assert.True(observation.Body.Length <= PlatformAlertDelivery.MaximumBodyLength);
        }
        foreach (var kind in Enum.GetValues<PlatformAlertKind>())
        {
            foreach (var key in kind == PlatformAlertKind.CertificateExpiry ? Sources.Select(source => $"certificate:{source}:expiry") : ["key"])
            {
                var (title, body) = PlatformAlertEvaluator.Recovered(kind, key, "Merkez", Base);
                AssertPlain(title);
                AssertPlain(body);
                Assert.Contains(Base + "/platform", body);
            }
        }
        var test = PlatformAlertEvaluator.Test(Base);
        AssertPlain(test.Title);
        AssertPlain(test.Body);
    }

    [Fact]
    public void A_full_storage_area_is_described_with_readable_sizes()
    {
        var area = PlatformAlertEvaluator.Evaluate([StorageArea(StorageCapacityStatus.Critical)], 0, [], Stopped(0, 0), Base)[0];

        Assert.Equal("Depolama alanı neredeyse dolu: Merkez", area.Title);
        Assert.Contains("12,4 GB", area.Body);
        Assert.Contains("500 GB", area.Body);
        Assert.EndsWith($"{Base}/platform/storage/areas", area.Body);
    }

    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(999L, "999 B")]
    [InlineData(1_500L, "1,5 KB")]
    [InlineData(999_960L, "1 MB")]
    [InlineData(2_000_000_000_000L, "2 TB")]
    public void Sizes_use_the_largest_fitting_unit(long bytes, string expected) =>
        Assert.Equal(expected, NotificationMessageFormatter.Size(bytes));

    [Fact]
    public void No_link_is_written_without_a_public_address()
    {
        Assert.All(Everything(null), observation => Assert.DoesNotContain("/platform", observation.Body));
        Assert.DoesNotContain("/platform", PlatformAlertEvaluator.Test(null).Body);
        Assert.DoesNotContain("/platform", PlatformAlertEvaluator.Recovered(PlatformAlertKind.SilentAgents, "agents:silent", "Agents", null).Body);
    }

    [Fact]
    public void Stopped_deletions_name_the_workspaces_and_what_can_be_started_again()
    {
        var body = PlatformAlertEvaluator.Evaluate([], 0, [], Stopped(7, 5), Base)[1].Body;

        Assert.Contains("Globex (3), Contoso (2), Acme (1) ve 1 çalışma alanı daha", body);
        Assert.Contains("İlgili çalışma alanını açıp silmeyi yeniden başlatın.", body);
        Assert.Contains("Bunların 2 tanesini", body);
    }

    [Fact]
    public void Every_known_failure_code_has_its_own_words()
    {
        var codes = typeof(BackupFailureCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral).Select(field => (string)field.GetRawConstantValue()!).Where(BackupFailureCodes.IsKnown).ToList();
        Assert.NotEmpty(codes);
        foreach (var code in codes)
        {
            var row = new FailedRunDigestRow(Guid.NewGuid(), "Acme", code, 1, Guid.NewGuid(), Guid.NewGuid(), Expiry);
            var body = FailedRunDigest.Build([row], 50, null)!.Body;
            Assert.DoesNotContain("diğer nedenler", body);
            Assert.DoesNotContain(code, body);
            AssertPlain(body);
            Assert.DoesNotContain("/platform", body);
        }
    }
}
