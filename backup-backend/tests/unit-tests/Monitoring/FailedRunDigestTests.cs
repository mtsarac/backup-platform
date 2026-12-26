using BackupPlatform.Api.Monitoring;
using BackupPlatform.Application.Monitoring;
using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Notifications;

namespace BackupPlatform.UnitTests.Monitoring;

public sealed class FailedRunDigestTests
{
    private static readonly Guid Acme = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Beta = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Job = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Run = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private const string Base = "https://backup.example.com";

    private static FailedRunDigestRow Row(Guid tenant, string name, string? reason, int count, DateTimeOffset? latest = null) =>
        new(tenant, name, reason, count, Job, Run, latest ?? DateTimeOffset.UnixEpoch);

    private static FailedRunDigestContent? English(IReadOnlyList<FailedRunDigestRow> rows, int maxRuns, string? publicBaseUrl) =>
        FailedRunDigest.Build(rows, maxRuns, publicBaseUrl, NotificationLanguage.English);

    [Fact]
    public void The_digest_is_turkish_by_default_and_carries_links_only_with_a_public_address()
    {
        FailedRunDigestRow[] rows = [Row(Acme, "Acme", "StorageUnavailable", 2)];

        var content = FailedRunDigest.Build(rows, maxRuns: 50, Base);

        Assert.NotNull(content);
        Assert.Equal("Başarısız yedeklemeler: 2", content.Title);
        Assert.StartsWith("1 çalışma alanında 2 yedekleme başarısız oldu.", content.Body);
        Assert.Contains("Acme çalışma alanında 2 yedekleme başarısız oldu: depolama geçici olarak kullanılamadı (2).", content.Body);
        Assert.Contains($"Çalışma alanı: {Base}/platform/tenants/{Acme:D}", content.Body);
        Assert.DoesNotContain("/platform", FailedRunDigest.Build(rows, maxRuns: 50, null)!.Body);
    }

    [Fact]
    public void Groups_by_workspace_largest_first_and_names_the_two_most_frequent_causes()
    {
        var content = English(
            [
                Row(Beta, "Beta", "SqlBackupFailed", 2),
                Row(Acme, "Acme", "StorageUnavailable", 3),
                Row(Acme, "Acme", "AuthenticationFailed", 2)
            ],
            maxRuns: 50, Base);

        Assert.NotNull(content);
        Assert.Equal(7, content.Runs);
        Assert.Equal(2, content.Workspaces);
        Assert.Equal(7, content.ListedRuns);
        Assert.Equal("Failed backups: 7", content.Title);
        Assert.StartsWith("7 backup runs failed in 2 workspaces.", content.Body);
        Assert.Contains("Acme: 5 failed: the backup storage was temporarily unavailable (3), the database credentials were rejected (2).", content.Body);
        Assert.Contains("Beta: 2 failed: the backup could not be completed (2).", content.Body);
        Assert.True(content.Body.IndexOf("Acme", StringComparison.Ordinal) < content.Body.IndexOf("Beta", StringComparison.Ordinal));
        Assert.Contains($"Workspace: {Base}/platform/tenants/{Acme:D}", content.Body);
        Assert.Contains($"Job: {Base}/tenants/{Acme:D}/backup-jobs/{Job:D}", content.Body);
        Assert.Contains($"Latest failed run: {Base}/tenants/{Acme:D}/backup-runs/{Run:D}", content.Body);
    }

    [Fact]
    public void Only_the_two_largest_causes_are_named_and_the_rest_is_other()
    {
        var content = English(
            [
                Row(Acme, "Acme", "StorageUnavailable", 3),
                Row(Acme, "Acme", "AuthenticationFailed", 2),
                Row(Acme, "Acme", "OperationTimedOut", 1)
            ],
            maxRuns: 50, Base);

        Assert.NotNull(content);
        Assert.Contains("Acme: 6 failed: the backup storage was temporarily unavailable (3), the database credentials were rejected (2), other reasons (1).", content.Body);
    }

    [Fact]
    public void Unknown_codes_and_unlisted_causes_share_one_other_bucket()
    {
        var content = English(
            [
                Row(Acme, "Acme", "NotACode", 4),
                Row(Acme, "Acme", "StorageUnavailable", 3),
                Row(Acme, "Acme", "AuthenticationFailed", 2),
                Row(Acme, "Acme", "OperationTimedOut", 1)
            ],
            maxRuns: 50, Base);

        Assert.NotNull(content);
        Assert.Contains("Acme: 10 failed: the backup storage was temporarily unavailable (3), the database credentials were rejected (2), other reasons (5).", content.Body);
        Assert.Equal(1, Occurrences(content.Body, "other"));
    }

    [Fact]
    public void An_unknown_or_missing_failure_code_is_other()
    {
        var content = English([Row(Acme, "Acme", "NotACode", 2), Row(Acme, "Acme", null, 1)], maxRuns: 50, Base);

        Assert.NotNull(content);
        Assert.Contains("Acme: 3 failed: other reasons (3).", content.Body);
    }

    [Fact]
    public void The_run_cap_moves_the_rest_into_one_overflow_line_with_the_audit_link()
    {
        var rows = Enumerable.Range(0, 10)
            .Select(index => Row(Guid.NewGuid(), $"Workspace {index}", "StorageUnavailable", 10)).ToList();

        var content = English(rows, maxRuns: 30, Base);

        Assert.NotNull(content);
        Assert.Equal(100, content.Runs);
        Assert.Equal(30, content.ListedRuns);
        Assert.StartsWith("100 backup runs failed in 10 workspaces.", content.Body);
        Assert.Contains("Workspace 2: 10 failed", content.Body);
        Assert.DoesNotContain("Workspace 3", content.Body);
        Assert.Contains($"There are 70 more failed runs not listed here. Audit log: {Base}/platform/audit", content.Body);
    }

    [Fact]
    public void Workspace_names_are_flattened_without_control_characters_or_broken_surrogates()
    {
        var name = "Acme\r\nSpoofed: 99 failed" + new string('a', 100) + "\U0001F600";
        var content = English([Row(Acme, name, "StorageUnavailable", 1)], maxRuns: 50, Base);

        Assert.NotNull(content);
        Assert.DoesNotContain("\r", content.Body);
        Assert.DoesNotContain("\n", content.Body);
        Assert.Contains("Acme  Spoofed: 99 failed", content.Body);
        var surrogate = English([Row(Acme, new string('a', 99) + "\U0001F600", "StorageUnavailable", 1)], maxRuns: 50, Base);
        Assert.NotNull(surrogate);
        Assert.DoesNotContain("\uFFFD", surrogate.Body);
        Assert.Contains(new string('a', 99) + ": 1 failed", surrogate.Body);
    }

    [Fact]
    public void The_largest_workspace_is_listed_even_when_it_alone_exceeds_the_cap()
    {
        var content = English([Row(Acme, "Acme", "StorageUnavailable", 60)], maxRuns: 50, Base);

        Assert.NotNull(content);
        Assert.Contains("Acme: 60 failed", content.Body);
        Assert.Equal(50, content.ListedRuns);
        Assert.DoesNotContain("/backup-runs/", content.Body);
        Assert.Contains($"There are 10 more failed runs not listed here. Audit log: {Base}/platform/audit", content.Body);
    }

    [Fact]
    public void The_body_never_exceeds_the_delivery_limit_and_the_total_stays_in_the_first_line()
    {
        var rows = Enumerable.Range(0, 40)
            .Select(index => Row(Guid.NewGuid(), new string((char)('a' + index % 26), 100), "StorageUnavailable", 1)).ToList();

        var content = English(rows, maxRuns: 50, Base);

        Assert.NotNull(content);
        Assert.Equal(40, content.Runs);
        Assert.True(content.ListedRuns < 40);
        Assert.True(content.Body.Length <= PlatformAlertDelivery.MaximumBodyLength, $"body was {content.Body.Length} characters");
        Assert.StartsWith("40 backup runs failed in 40 workspaces.", content.Body);
        Assert.Contains($"There are {40 - content.ListedRuns} more failed runs not listed here. Audit log: {Base}/platform/audit", content.Body);
    }

    [Fact]
    public void No_failed_run_produces_no_message()
    {
        Assert.Null(English([], maxRuns: 50, Base));
    }

    [Fact]
    public void One_failed_run_reads_in_the_singular()
    {
        var content = English([Row(Acme, "Acme", "StorageUnavailable", 1)], maxRuns: 50, Base);

        Assert.NotNull(content);
        Assert.Equal("Failed backups: 1", content.Title);
        Assert.StartsWith("1 backup run failed in 1 workspace.", content.Body);
    }

    [Theory]
    [InlineData("FileAccessDenied", NotificationLanguage.Turkish, "yedeklenecek bir dosya veya klasör izin eksikliği nedeniyle okunamadı")]
    [InlineData("FileAccessDenied", NotificationLanguage.English, "a file or folder to back up could not be read because of missing permissions")]
    [InlineData("FileLocked", NotificationLanguage.Turkish, "yedeklenecek bir dosya başka bir program tarafından kullanıldığı için okunamadı")]
    [InlineData("FileLocked", NotificationLanguage.English, "a file to back up could not be read because another program is using it")]
    [InlineData("FileBackupFailed", NotificationLanguage.Turkish, "dosya yedekleme işlemi tamamlanamadı")]
    [InlineData("FileBackupFailed", NotificationLanguage.English, "the file backup could not be completed")]
    [InlineData("StagingDiskFull", NotificationLanguage.Turkish, "yedekleme bilgisayarının geçici klasöründe yer kalmadı")]
    [InlineData("StagingDiskFull", NotificationLanguage.English, "there is no space left in the backup computer's temporary folder")]
    public void File_and_staging_failure_codes_render_turkish_and_english_digest_text(string code, NotificationLanguage language, string expected)
    {
        var content = FailedRunDigest.Build([Row(Acme, "Acme", code, 1)], maxRuns: 50, Base, language);

        Assert.NotNull(content);
        Assert.Contains(expected, content.Body);
    }

    private static int Occurrences(string value, string text)
    {
        var count = 0;
        for (var index = value.IndexOf(text, StringComparison.Ordinal); index >= 0; index = value.IndexOf(text, index + text.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
