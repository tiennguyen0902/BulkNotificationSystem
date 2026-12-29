using Microsoft.EntityFrameworkCore;
using Notification.Domain.Enums;

namespace Notification.Infrastructure.Data;

/// <summary>
/// Closes a campaign once none of its deliveries is still open.
/// Shared by the worker (after each job) and by the recovery service
/// (safety net), so both use exactly the same rule.
/// </summary>
public static class CampaignCompletion
{
    /// <summary>
    /// Returns true if this call moved the campaign out of Running.
    /// Safe to call concurrently and repeatedly: the status guard makes
    /// the transition happen exactly once.
    /// </summary>
    public static async Task<bool> CompleteIfFinishedAsync(
        AppDbContext db,
        Guid campaignId,
        CancellationToken ct = default)
    {
        var open = await db.Deliveries.AnyAsync(x =>
            x.CampaignId == campaignId &&
            (x.Status == DeliveryStatus.Pending ||
             x.Status == DeliveryStatus.Processing), ct);

        if (open)
            return false;

        var anyFailed = await db.Deliveries.AnyAsync(x =>
            x.CampaignId == campaignId &&
            x.Status == DeliveryStatus.Failed, ct);

        var final = anyFailed
            ? CampaignStatus.CompletedWithFailures
            : CampaignStatus.Completed;

        var updated = await db.Campaigns
            .Where(x => x.Id == campaignId &&
                        x.Status == CampaignStatus.Running)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, final)
                .SetProperty(x => x.CompletedAt,
                    (DateTime?)DateTime.UtcNow), ct);

        return updated == 1;
    }
}
