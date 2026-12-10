using Microsoft.EntityFrameworkCore;
using Notification.Contracts.Messaging;
using Notification.Domain.Enums;
using Notification.Infrastructure.Data;

namespace Notification.Worker;

public enum ProcessResult { Done, Retry }

/// <summary>
/// Processes one notification job. Safe to run concurrently on many
/// worker instances and safe against redelivery (at-least-once).
/// </summary>
public sealed class DeliveryProcessor(
    AppDbContext db,
    ILogger<DeliveryProcessor> logger)
{
    public const int MaxAttempts = 3;

    public async Task<ProcessResult> ProcessAsync(
        NotificationJob job, CancellationToken ct)
    {
        // Atomic claim: only one worker can move Pending -> Processing.
        // A Processing row left by a crashed worker is reclaimable.
        var claimed = await db.Deliveries
            .Where(x => x.Id == job.DeliveryId &&
                (x.Status == DeliveryStatus.Pending ||
                 x.Status == DeliveryStatus.Processing))
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, DeliveryStatus.Processing)
                .SetProperty(x => x.AttemptCount, x => x.AttemptCount + 1),
                ct);

        if (claimed == 0)
        {
            logger.LogInformation(
                "Delivery {Id} already finished or missing; skipping.",
                job.DeliveryId);
            return ProcessResult.Done; // idempotent duplicate
        }

        var delivery = await db.Deliveries
            .Include(x => x.Employee)
            .AsNoTracking()
            .FirstAsync(x => x.Id == job.DeliveryId, ct);

        try
        {
            await SendAsync(delivery.Employee.Email, ct);

            await db.Deliveries
                .Where(x => x.Id == job.DeliveryId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status, DeliveryStatus.Sent)
                    .SetProperty(x => x.SentAt, (DateTime?)DateTime.UtcNow)
                    .SetProperty(x => x.ErrorMessage, (string?)null), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var permanent = delivery.AttemptCount >= MaxAttempts;
            var msg = ex.Message.Length > 2000 ? ex.Message[..2000] : ex.Message;

            await db.Deliveries
                .Where(x => x.Id == job.DeliveryId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status,
                        permanent ? DeliveryStatus.Failed : DeliveryStatus.Pending)
                    .SetProperty(x => x.ErrorMessage, msg), ct);

            logger.LogWarning(ex,
                "Delivery {Id} failed (attempt {N}/{Max}).",
                job.DeliveryId, delivery.AttemptCount, MaxAttempts);

            if (!permanent) return ProcessResult.Retry;
        }

        await CompleteCampaignIfFinishedAsync(job.CampaignId, ct);
        return ProcessResult.Done;
    }

    // Replace with a real channel (SMTP, push...) later.
    private static async Task SendAsync(string email, CancellationToken ct)
    {
        await Task.Delay(Random.Shared.Next(50, 200), ct);
        if (Random.Shared.Next(100) < 5)
            throw new InvalidOperationException(
                $"Simulated delivery failure to {email}.");
    }

    private async Task CompleteCampaignIfFinishedAsync(
        Guid campaignId, CancellationToken ct)
    {
        var open = await db.Deliveries.AnyAsync(x =>
            x.CampaignId == campaignId &&
            (x.Status == DeliveryStatus.Pending ||
             x.Status == DeliveryStatus.Processing), ct);
        if (open) return;

        var anyFailed = await db.Deliveries.AnyAsync(x =>
            x.CampaignId == campaignId &&
            x.Status == DeliveryStatus.Failed, ct);

        var final = anyFailed
            ? CampaignStatus.CompletedWithFailures
            : CampaignStatus.Completed;

        // Status guard makes this happen exactly once.
        await db.Campaigns
            .Where(x => x.Id == campaignId &&
                        x.Status == CampaignStatus.Running)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, final)
                .SetProperty(x => x.CompletedAt, (DateTime?)DateTime.UtcNow),
                ct);
    }
}
