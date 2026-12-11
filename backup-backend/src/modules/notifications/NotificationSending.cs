using BackupPlatform.Domain.Notifications;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Notifications;

public enum SendStatus
{
    Sent,
    Retry,
    Failed
}

public readonly record struct SendOutcome(SendStatus Status, string? Code = null, TimeSpan? RetryAfter = null)
{
    public static SendOutcome Sent { get; } = new(SendStatus.Sent);
    public static SendOutcome Transient(string code, TimeSpan? retryAfter = null) => new(SendStatus.Retry, code, retryAfter);
    public static SendOutcome Permanent(string code) => new(SendStatus.Failed, code);
}

public interface INotificationSender
{
    NotificationChannelKind Kind { get; }

    Task<SendOutcome> SendAsync(DeliveryWork work, CancellationToken cancellationToken);
}

public sealed class NotificationDeliveryProcessor(
    INotificationStore store, IEnumerable<INotificationSender> senders, NotificationOptions options, TimeProvider time, ILogger<NotificationDeliveryProcessor> logger)
{
    private readonly Dictionary<NotificationChannelKind, INotificationSender> _senders = senders.ToDictionary(sender => sender.Kind);

    public async Task<int> ProcessAsync(string owner, CancellationToken cancellationToken)
    {
        var work = await store.ClaimDueAsync(owner, time.GetUtcNow(), options.DeliveryBatchSize, options.LeaseDuration, options.MaxAttempts, cancellationToken);
        if (work.Count == 0) return 0;
        using var gate = new SemaphoreSlim(options.MaxConcurrentDeliveries);
        await Task.WhenAll(work.Select(async item =>
        {
            await gate.WaitAsync(cancellationToken);
            try { await DeliverAsync(owner, item, cancellationToken); }
            finally { gate.Release(); }
        }));
        return work.Count;
    }

    private async Task DeliverAsync(string owner, DeliveryWork work, CancellationToken cancellationToken)
    {
        DeliveryResult result;
        if (work.Skip is { } skip)
        {
            result = new DeliveryResult(skip.Status, skip.Code);
        }
        else
        {
            var outcome = await SendAsync(work, cancellationToken);
            var now = time.GetUtcNow();
            result = outcome.Status switch
            {
                SendStatus.Sent => new DeliveryResult(NotificationDeliveryStatus.Sent),
                SendStatus.Retry when work.Attempt < options.MaxAttempts => new DeliveryResult(NotificationDeliveryStatus.Pending, outcome.Code, now + Backoff(work.Attempt, outcome.RetryAfter)),
                SendStatus.Retry => new DeliveryResult(NotificationDeliveryStatus.Failed, outcome.Code),
                _ => new DeliveryResult(NotificationDeliveryStatus.Failed, outcome.Code)
            };
        }
        try
        {
            if (!await store.CompleteAsync(work.DeliveryId, owner, work.Attempt, result, time.GetUtcNow(), cancellationToken))
                logger.LogWarning("Notification delivery {DeliveryId} lost its lease before the result was recorded; the new owner's result stands.", work.DeliveryId);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError("Recording the result of notification delivery {DeliveryId} failed ({ExceptionType}).", work.DeliveryId, exception.GetType().Name);
        }
    }

    private async Task<SendOutcome> SendAsync(DeliveryWork work, CancellationToken cancellationToken)
    {
        if (!_senders.TryGetValue(work.Kind, out var sender)) return SendOutcome.Permanent("no_sender");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.SendTimeout);
        try
        {
            return await sender.SendAsync(work, timeout.Token).WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return SendOutcome.Transient("timeout");
        }
        catch (Exception exception)
        {
            logger.LogWarning("Notification delivery {DeliveryId} failed unexpectedly ({ExceptionType}).", work.DeliveryId, exception.GetType().Name);
            return SendOutcome.Transient("send_failed");
        }
    }

    internal TimeSpan Backoff(int attempt, TimeSpan? retryAfter)
    {
        var exponential = options.BackoffBase.TotalSeconds * Math.Pow(2, Math.Max(0, attempt - 1));
        var seconds = Math.Min(exponential, options.BackoffMax.TotalSeconds) * (0.8 + Random.Shared.NextDouble() * 0.4);
        var delay = TimeSpan.FromSeconds(seconds);
        if (retryAfter is { } requested && requested > delay) delay = requested;
        return delay > options.BackoffMax ? options.BackoffMax : delay;
    }
}
