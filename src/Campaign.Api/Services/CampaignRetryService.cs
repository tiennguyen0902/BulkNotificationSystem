using Microsoft.EntityFrameworkCore;
using Notification.Contracts.Campaigns;
using Notification.Domain.Enums;
using Notification.Infrastructure.Data;

namespace Campaign.Api.Services;

public class CampaignRetryService(AppDbContext db)
{
    /// <summary>
    /// Re-queues every Failed delivery of a finished campaign.
    /// Returns null if the campaign does not exist.
    /// </summary>
    public async Task<RetryFailedResponse?> RetryFailedAsync(
        Guid campaignId, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var exists = await db.Campaigns.AnyAsync(
            x => x.Id == campaignId, ct);
        if (!exists) return null;

        // Atomic reopen: only a finished campaign can be retried, and
        // only one concurrent caller can win this transition.
        var reopened = await db.Campaigns
            .Where(x => x.Id == campaignId &&
                x.Status == CampaignStatus.CompletedWithFailures)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, CampaignStatus.Running)
                .SetProperty(x => x.CompletedAt, (DateTime?)null), ct);

        if (reopened != 1)
            throw new InvalidOperationException(
                "Only campaigns completed with failures can be retried.");

        var now = DateTime.UtcNow;

        var deliveryIds = await db.Deliveries
            .Where(x => x.CampaignId == campaignId &&
                        x.Status == DeliveryStatus.Failed)
            .Select(x => x.Id)
            .ToListAsync(ct);

        await db.Deliveries
            .Where(x => x.CampaignId == campaignId &&
                        x.Status == DeliveryStatus.Failed)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, DeliveryStatus.Pending)
                .SetProperty(x => x.AttemptCount, 0)
                .SetProperty(x => x.LockedUntil, (DateTime?)null)
                .SetProperty(x => x.ErrorMessage, (string?)null), ct);

        // The outbox row is unique per delivery: reset it so the
        // dispatcher publishes the job again.
        await db.OutboxMessages
            .Where(x => deliveryIds.Contains(x.DeliveryId))
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.PublishedAt, (DateTime?)null)
                .SetProperty(x => x.AttemptCount, 0)
                .SetProperty(x => x.ErrorMessage, (string?)null)
                .SetProperty(x => x.NextAttemptAt, now), ct);

        await tx.CommitAsync(ct);

        return new RetryFailedResponse(
            campaignId, CampaignStatus.Running.ToString(),
            deliveryIds.Count);
    }
}
