using Microsoft.EntityFrameworkCore;
using Notification.Contracts.Messaging;
using Notification.Domain;
using Notification.Domain.Enums;
using Notification.Infrastructure.Data;

namespace Notification.Worker;

public enum ProcessResult
{
    /// <summary>Notification sent and recorded.</summary>
    Sent,

    /// <summary>Send failed; a later retry was scheduled.</summary>
    RetryScheduled,

    /// <summary>Send failed for the last allowed time.</summary>
    Failed,

    /// <summary>Delivery was already finished (duplicate job).</summary>
    Duplicate,

    /// <summary>Another worker is processing this delivery right now.</summary>
    Busy,

    /// <summary>Our lease ran out before we finished; someone else owns it.</summary>
    LeaseLost
}

/// <summary>
/// Processes one notification job. Safe to run concurrently on many
/// worker instances and safe against redelivery (at-least-once).
///
/// Every result means "the message can be acked": retries are scheduled
/// through the outbox table, never by requeueing the message.
/// </summary>
public sealed class DeliveryProcessor(
    AppDbContext db,
    WorkerOptions options,
    ILogger<DeliveryProcessor> logger)
{
    public async Task<ProcessResult> ProcessAsync(
        NotificationJob job, CancellationToken ct)
    {
        var now = DateTime.UtcNow;

        // The lease end doubles as our ownership token, so keep it at a
        // precision the database stores exactly.
        var leaseUntil = TruncateToMilliseconds(
            now.AddSeconds(options.LeaseSeconds));

        // Atomic claim. Only one worker can win it:
        //  - Pending                      -> free to take
        //  - Processing + expired lease   -> its worker died, take over
        //  - Processing + live lease      -> someone is sending it NOW,
        //                                    so a duplicate job must not
        //                                    send it a second time
        var claimed = await db.Deliveries
            .Where(x => x.Id == job.DeliveryId &&
                (x.Status == DeliveryStatus.Pending ||
                 (x.Status == DeliveryStatus.Processing &&
                  (x.LockedUntil == null || x.LockedUntil < now))))
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, DeliveryStatus.Processing)
                .SetProperty(x => x.LockedUntil, (DateTime?)leaseUntil)
                .SetProperty(x => x.AttemptCount, x => x.AttemptCount + 1),
                ct);

        if (claimed == 0)
            return await HandleUnclaimedAsync(job, ct);

        int attempt;

        try
        {
            var delivery = await db.Deliveries
                .AsNoTracking()
                .Where(x => x.Id == job.DeliveryId)
                .Select(x => new
                {
                    x.AttemptCount,
                    x.Employee.Email
                })
                .FirstAsync(ct);

            attempt = delivery.AttemptCount;

            try
            {
                await SendAsync(delivery.Email, ct);
            }
            catch (Exception ex) when (
                ex is not OperationCanceledException ||
                !ct.IsCancellationRequested)
            {
                return await HandleSendFailureAsync(
                    job, attempt, leaseUntil, ex, ct);
            }
        }
        catch (OperationCanceledException)
            when (ct.IsCancellationRequested)
        {
            // Worker is shutting down before the send finished: give the
            // delivery back so another worker can take it immediately
            // instead of waiting for the lease to expire.
            await ReleaseClaimAsync(job.DeliveryId, leaseUntil);
            throw;
        }

        // The notification is out. Record it even if the worker is being
        // stopped right now, otherwise it would be sent again later.
        var marked = await db.Deliveries
            .Where(x => x.Id == job.DeliveryId &&
                        x.Status == DeliveryStatus.Processing &&
                        x.LockedUntil == leaseUntil)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, DeliveryStatus.Sent)
                .SetProperty(x => x.SentAt, (DateTime?)DateTime.UtcNow)
                .SetProperty(x => x.ErrorMessage, (string?)null)
                .SetProperty(x => x.LockedUntil, (DateTime?)null),
                CancellationToken.None);

        if (marked == 0)
        {
            logger.LogWarning(
                "Delivery {Id}: lease expired before the send finished " +
                "(attempt {N}); another worker has taken it over. " +
                "Consider a larger Worker:LeaseSeconds.",
                job.DeliveryId, attempt);

            return ProcessResult.LeaseLost;
        }

        await CampaignCompletion.CompleteIfFinishedAsync(
            db, job.CampaignId, ct);

        return ProcessResult.Sent;
    }

    private async Task<ProcessResult> HandleUnclaimedAsync(
        NotificationJob job, CancellationToken ct)
    {
        var current = await db.Deliveries
            .AsNoTracking()
            .Where(x => x.Id == job.DeliveryId)
            .Select(x => new { x.Status, x.LockedUntil })
            .FirstOrDefaultAsync(ct);

        if (current is null)
        {
            logger.LogWarning(
                "Delivery {Id} does not exist; dropping job.",
                job.DeliveryId);

            return ProcessResult.Duplicate;
        }

        if (current.Status == DeliveryStatus.Processing)
        {
            // If that worker dies, the recovery service re-queues the
            // delivery once its lease has expired.
            logger.LogInformation(
                "Delivery {Id} is being processed by another worker " +
                "(lease until {LeaseUntil:O}); skipping duplicate job.",
                job.DeliveryId, current.LockedUntil);

            return ProcessResult.Busy;
        }

        if (current.Status == DeliveryStatus.Pending)
        {
            // Lost a race with a worker that just scheduled a retry.
            return ProcessResult.Duplicate;
        }

        logger.LogInformation(
            "Delivery {Id} already finished ({Status}); skipping.",
            job.DeliveryId, current.Status);

        // Covers a worker that crashed right after finishing the last
        // delivery, before it could close the campaign.
        await CampaignCompletion.CompleteIfFinishedAsync(
            db, job.CampaignId, ct);

        return ProcessResult.Duplicate;
    }

    private async Task<ProcessResult> HandleSendFailureAsync(
        NotificationJob job,
        int attempt,
        DateTime leaseUntil,
        Exception error,
        CancellationToken ct)
    {
        var message = error.Message.Length > 2000
            ? error.Message[..2000]
            : error.Message;

        var permanent = attempt >= DeliveryRules.MaxAttempts;

        logger.LogWarning(error,
            "Delivery {Id} failed (attempt {N}/{Max}).",
            job.DeliveryId, attempt, DeliveryRules.MaxAttempts);

        if (permanent)
        {
            var failed = await db.Deliveries
                .Where(x => x.Id == job.DeliveryId &&
                            x.Status == DeliveryStatus.Processing &&
                            x.LockedUntil == leaseUntil)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status, DeliveryStatus.Failed)
                    .SetProperty(x => x.ErrorMessage, message)
                    .SetProperty(x => x.LockedUntil, (DateTime?)null),
                    ct);

            if (failed == 0)
                return ProcessResult.LeaseLost;

            await CampaignCompletion.CompleteIfFinishedAsync(
                db, job.CampaignId, ct);

            return ProcessResult.Failed;
        }

        // Transient failure: put the delivery back to Pending and let the
        // outbox dispatcher publish the job again after a delay. Both
        // changes commit together, so a retry is never lost.
        var retryAt = DateTime.UtcNow.Add(RetryDelay(attempt));

        await using var tx =
            await db.Database.BeginTransactionAsync(ct);

        var released = await db.Deliveries
            .Where(x => x.Id == job.DeliveryId &&
                        x.Status == DeliveryStatus.Processing &&
                        x.LockedUntil == leaseUntil)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, DeliveryStatus.Pending)
                .SetProperty(x => x.ErrorMessage, message)
                .SetProperty(x => x.LockedUntil, (DateTime?)null),
                ct);

        if (released == 0)
        {
            await tx.RollbackAsync(ct);
            return ProcessResult.LeaseLost;
        }

        await db.OutboxMessages
            .Where(x => x.DeliveryId == job.DeliveryId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.PublishedAt, (DateTime?)null)
                .SetProperty(x => x.NextAttemptAt, retryAt)
                .SetProperty(x => x.ErrorMessage, (string?)null),
                ct);

        await tx.CommitAsync(ct);

        logger.LogInformation(
            "Delivery {Id} will be retried at {RetryAt:O}.",
            job.DeliveryId, retryAt);

        return ProcessResult.RetryScheduled;
    }

    private async Task ReleaseClaimAsync(
        Guid deliveryId, DateTime leaseUntil)
    {
        try
        {
            using var timeout = new CancellationTokenSource(
                TimeSpan.FromSeconds(5));

            await db.Deliveries
                .Where(x => x.Id == deliveryId &&
                            x.Status == DeliveryStatus.Processing &&
                            x.LockedUntil == leaseUntil)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status, DeliveryStatus.Pending)
                    .SetProperty(x => x.LockedUntil, (DateTime?)null)
                    .SetProperty(x => x.AttemptCount,
                        x => x.AttemptCount - 1),
                    timeout.Token);
        }
        catch (Exception ex)
        {
            // Not fatal: the lease expires and recovery picks it up.
            logger.LogWarning(ex,
                "Could not release delivery {Id} during shutdown.",
                deliveryId);
        }
    }

    /// <summary>5s, 15s, 45s ... capped at 5 minutes.</summary>
    private TimeSpan RetryDelay(int attempt)
    {
        var seconds = options.RetryBaseDelaySeconds *
            Math.Pow(3, Math.Max(0, attempt - 1));

        return TimeSpan.FromSeconds(Math.Min(seconds, 300));
    }

    private static DateTime TruncateToMilliseconds(DateTime value) =>
        new(value.Ticks - value.Ticks % TimeSpan.TicksPerMillisecond,
            DateTimeKind.Utc);

    // Replace with a real channel (SMTP, push...) later.
    private static async Task SendAsync(string email, CancellationToken ct)
    {
        await Task.Delay(Random.Shared.Next(50, 200), ct);
        if (Random.Shared.Next(100) < 5)
            throw new InvalidOperationException(
                $"Simulated delivery failure to {email}.");
    }
}
