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
    private static readonly NotificationLanguage[] Languages = [NotificationLanguage.Turkish, NotificationLanguage.English];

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

    private static IReadOnlyList<PlatformAlertObservation> Everything(NotificationLanguage language, string? baseUrl = Base) =>
        PlatformAlertEvaluator.Evaluate(
            [StorageArea(StorageCapacityStatus.Critical), StorageArea(StorageCapacityStatus.Warning), StorageArea(StorageCapacityStatus.CapacityUnavailable, null, null), StorageArea(StorageCapacityStatus.Available)],
            3,
            Sources.SelectMany(source => States.Select(state => Certificate(source, state))).ToList(),
            Stopped(7, 5), baseUrl, language);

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
    public void Every_alert_kind_has_a_plain_title_and_text_in_both_languages()
    {
        foreach (var language in Languages)
        {
            var observations = Everything(language);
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
                    var (title, body) = PlatformAlertEvaluator.Recovered(kind, key, "Merkez", Base, language);
                    AssertPlain(title);
                    AssertPlain(body);
                    Assert.Contains(Base + "/platform", body);
                }
            }
            var test = PlatformAlertEvaluator.Test(Base, language);
            AssertPlain(test.Title);
            AssertPlain(test.Body);
        }
    }

    [Fact]
    public void The_two_languages_have_their_own_texts_and_turkish_is_the_default()
    {
        var turkish = Everything(NotificationLanguage.Turkish);
        var english = Everything(NotificationLanguage.English);
        Assert.All(turkish.Zip(english), pair =>
        {
            Assert.NotEqual(pair.First.Title, pair.Second.Title);
            Assert.NotEqual(pair.First.Body, pair.Second.Body);
        });
        var byDefault = PlatformAlertEvaluator.Evaluate([StorageArea(StorageCapacityStatus.Critical)], 0, [], Stopped(0, 0), Base);
        Assert.Equal(turkish[0].Body, byDefault[0].Body);
    }

    [Theory]
    [InlineData(NotificationLanguage.Turkish, "Depolama alanı neredeyse dolu: Merkez", "12,4 GB", "500 GB")]
    [InlineData(NotificationLanguage.English, "Storage area is nearly full: Merkez", "12.4 GB", "500 GB")]
    public void A_full_storage_area_is_described_with_readable_sizes(NotificationLanguage language, string title, string free, string total)
    {
        var area = PlatformAlertEvaluator.Evaluate([StorageArea(StorageCapacityStatus.Critical)], 0, [], Stopped(0, 0), Base, language)[0];

        Assert.Equal(title, area.Title);
        Assert.Contains(free, area.Body);
        Assert.Contains(total, area.Body);
        Assert.EndsWith($"{Base}/platform/storage/areas", area.Body);
    }

    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(999L, "999 B")]
    [InlineData(1_500L, "1,5 KB")]
    [InlineData(999_960L, "1 MB")]
    [InlineData(2_000_000_000_000L, "2 TB")]
    public void Sizes_use_the_largest_fitting_unit(long bytes, string expected) =>
        Assert.Equal(expected, NotificationMessageFormatter.Size(bytes, NotificationLanguage.Turkish));

    [Fact]
    public void No_link_is_written_without_a_public_address()
    {
        foreach (var language in Languages)
        {
            Assert.All(Everything(language, null), observation => Assert.DoesNotContain("/platform", observation.Body));
            Assert.DoesNotContain("/platform", PlatformAlertEvaluator.Test(null, language).Body);
            Assert.DoesNotContain("/platform", PlatformAlertEvaluator.Recovered(PlatformAlertKind.SilentAgents, "agents:silent", "Agents", null, language).Body);
        }
    }

    [Fact]
    public void Stopped_deletions_name_the_workspaces_and_what_can_be_started_again()
    {
        var body = PlatformAlertEvaluator.Evaluate([], 0, [], Stopped(7, 5), Base, NotificationLanguage.English)[1].Body;

        Assert.Contains("Globex (3), Contoso (2), Acme (1) and 1 more", body);
        Assert.Contains("start the deletion again", body);
        Assert.Contains("2 of them", body);
    }

    [Fact]
    public void Every_known_failure_code_has_its_own_words_in_both_languages()
    {
        var codes = typeof(BackupFailureCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral).Select(field => (string)field.GetRawConstantValue()!).Where(BackupFailureCodes.IsKnown).ToList();
        Assert.NotEmpty(codes);
        foreach (var code in codes)
        {
            var row = new FailedRunDigestRow(Guid.NewGuid(), "Acme", code, 1, Guid.NewGuid(), Guid.NewGuid(), Expiry);
            var turkish = FailedRunDigest.Build([row], 50, null)!.Body;
            var english = FailedRunDigest.Build([row], 50, null, NotificationLanguage.English)!.Body;
            Assert.DoesNotContain("diğer nedenler", turkish);
            Assert.DoesNotContain("other reasons", english);
            Assert.DoesNotContain(code, turkish);
            Assert.DoesNotContain(code, english);
            AssertPlain(turkish);
            AssertPlain(english);
            Assert.DoesNotContain("/platform", turkish);
        }
    }
}
