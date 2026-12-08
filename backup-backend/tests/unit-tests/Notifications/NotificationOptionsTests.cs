using BackupPlatform.Notifications;

namespace BackupPlatform.UnitTests.Notifications;

public sealed class NotificationOptionsTests
{
    [Fact]
    public void Defaults_AreValid() => Assert.Empty(new NotificationOptions().Validate());

    [Fact]
    public void LeaseShorterThanTheQueuedSendsOfOneBatch_IsRefused()
    {
        var options = new NotificationOptions { DeliveryBatchSize = 500, MaxConcurrentDeliveries = 1 };

        Assert.NotEmpty(options.Validate());
    }

    [Fact]
    public void LeaseCoveringEveryQueuedSend_IsAccepted()
    {
        var options = new NotificationOptions { DeliveryBatchSize = 500, MaxConcurrentDeliveries = 1, LeaseDuration = TimeSpan.FromHours(3) };

        Assert.Empty(options.Validate());
    }
}
