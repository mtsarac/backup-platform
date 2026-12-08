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
            var work = Work(NotificationChannelKind.Sms, "+905551112233", type: NotificationEventTypes.BackupSizeAnomaly, subjectName: name);

            var shortText = NotificationMessageFormatter.Render(work.Event).Short;

            Assert.True(IsWellFormed(shortText), $"padding {padding}");
        }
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
