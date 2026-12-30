using BackupPlatform.Domain.Notifications;
using BackupPlatform.Notifications;
using static BackupPlatform.UnitTests.Notifications.Support.NotificationTestData;

namespace BackupPlatform.UnitTests.Notifications;

public sealed class NotificationMessageFormatterTests
{
    [Fact]
    public void Flatten_NeverCutsASurrogatePairInHalf()
    {
        var flattened = NotificationMessageFormatter.Flatten(new string('a', 99) + "😀tail");

        Assert.True(IsWellFormed(flattened));
    }

    [Fact]
    public void ShortText_NeverEndsInALoneSurrogate()
    {
        for (var padding = 0; padding < 10; padding++)
        {
            var name = new string('b', 80 + padding) + string.Concat(Enumerable.Repeat("😀", 20));
            var work = Work(NotificationChannelKind.Sms, "+905551112233", type: NotificationEventTypes.BackupSizeSmall, subjectName: name);

            var shortText = NotificationMessageFormatter.Render(work.Event).Short;

            Assert.True(IsWellFormed(shortText), $"padding {padding}");
        }
    }

    [Theory]
    [InlineData(NotificationLanguage.Turkish, "200 MB boyutunda; bir önceki tam yedek 1,5 GB boyutundaydı")]
    [InlineData(NotificationLanguage.English, "is 200 MB; the previous full backup was 1.5 GB")]
    public void Size_warning_shows_both_readable_sizes(NotificationLanguage language, string expected)
    {
        var work = Work(NotificationChannelKind.Email, "a@example.com", type: NotificationEventTypes.BackupSizeSmall,
            facts: new Dictionary<string, string> { ["sizeBytes"] = "200000000", ["previousSizeBytes"] = "1500000000" });

        var text = NotificationMessageFormatter.Render(work.Event, language).Text;

        Assert.Contains(expected, text);
        Assert.DoesNotContain("200000000", text);
        Assert.DoesNotContain("1500000000", text);
    }

    [Theory]
    [InlineData(BackupPlatform.Domain.Backups.BackupFailureCodes.FileAccessDenied, NotificationLanguage.Turkish, "yedeklenecek bir dosya veya klasör izin eksikliği nedeniyle okunamadı")]
    [InlineData(BackupPlatform.Domain.Backups.BackupFailureCodes.FileAccessDenied, NotificationLanguage.English, "a file or folder to back up could not be read because of missing permissions")]
    [InlineData(BackupPlatform.Domain.Backups.BackupFailureCodes.FileLocked, NotificationLanguage.Turkish, "yedeklenecek bir dosya başka bir program tarafından kullanıldığı için okunamadı")]
    [InlineData(BackupPlatform.Domain.Backups.BackupFailureCodes.FileLocked, NotificationLanguage.English, "a file to back up could not be read because another program is using it")]
    [InlineData(BackupPlatform.Domain.Backups.BackupFailureCodes.FileBackupFailed, NotificationLanguage.Turkish, "dosya yedekleme işlemi tamamlanamadı")]
    [InlineData(BackupPlatform.Domain.Backups.BackupFailureCodes.FileBackupFailed, NotificationLanguage.English, "the file backup could not be completed")]
    [InlineData(BackupPlatform.Domain.Backups.BackupFailureCodes.StagingDiskFull, NotificationLanguage.Turkish, "yedekleme bilgisayarının geçici klasöründe yer kalmadı")]
    [InlineData(BackupPlatform.Domain.Backups.BackupFailureCodes.StagingDiskFull, NotificationLanguage.English, "there is no space left in the backup computer's temporary folder")]
    [InlineData(BackupPlatform.Domain.Backups.BackupFailureCodes.StagingInvalid, NotificationLanguage.Turkish, "yedekleme programının geçici klasörüne yazılamadı")]
    [InlineData(BackupPlatform.Domain.Backups.BackupFailureCodes.StagingInvalid, NotificationLanguage.English, "could not write to the backup program's temporary folder")]
    public void File_backup_failure_codes_render_consistent_texts(string code, NotificationLanguage language, string expected)
    {
        var work = Work(NotificationChannelKind.Email, "a@example.com", type: NotificationEventTypes.BackupFailed,
            facts: new Dictionary<string, string> { ["code"] = code });

        var text = NotificationMessageFormatter.Render(work.Event, language).Text;

        Assert.Contains(expected, text);
    }

    private static bool IsWellFormed(string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            if (char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1])) index++;
            else if (char.IsSurrogate(text[index])) return false;
        }
        return true;
    }
}
