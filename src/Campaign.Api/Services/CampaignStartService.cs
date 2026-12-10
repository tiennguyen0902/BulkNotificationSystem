using Microsoft.EntityFrameworkCore;
using Notification.Contracts.Campaigns;
using Notification.Domain.Entities;
using Notification.Domain.Enums;
using Notification.Infrastructure.Data;

namespace Campaign.Api.Services;

public class CampaignStartService(AppDbContext db)
{
    public async Task<StartCampaignResponse?> StartAsync(
        Guid campaignId,
        CancellationToken ct = default)
    {
        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        var campaign = await db.Campaigns
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.Id == campaignId, ct);

        if (campaign is null)
            return null;

        if (campaign.Status != CampaignStatus.Draft)
        {
            throw new InvalidOperationException(
                "Only draft campaigns can be started.");
        }

        var deliveries = await db.Deliveries
            .AsNoTracking()
            .Where(x =>
                x.CampaignId == campaignId &&
                x.Status == DeliveryStatus.Pending)
            .ToListAsync(ct);

        if (deliveries.Count == 0)
        {
            throw new InvalidOperationException(
                "Campaign has no pending deliveries.");
        }

        var now = DateTime.UtcNow;

        var updated = await db.Campaigns
            .Where(x =>
                x.Id == campaignId &&
                x.Status == CampaignStatus.Draft)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(
                    x => x.Status,
                    CampaignStatus.Running)
                .SetProperty(
                    x => x.StartedAt,
                    (DateTime?)now), ct);

        if (updated != 1)
        {
            throw new InvalidOperationException(
                "Campaign has already been started.");
        }

        var messages = deliveries.Select(delivery =>
            new OutboxMessage
            {
                DeliveryId = delivery.Id,
                CampaignId = campaignId,
                EmployeeId = delivery.EmployeeId,
                CreatedAt = now,
                NextAttemptAt = now
            }).ToList();

        db.OutboxMessages.AddRange(messages);

        await db.SaveChangesAsync(ct);

        await transaction.CommitAsync(ct);

        return new StartCampaignResponse(
            campaignId,
            CampaignStatus.Running.ToString(),
            messages.Count,
            now
        );
    }
}
