using Microsoft.EntityFrameworkCore;
using Notification.Contracts.Notifications;
using Notification.Domain.Enums;
using Notification.Infrastructure.Data;

namespace Campaign.Api.Services;

/// <summary>
/// The employee side of a campaign: the inbox, and the tracking of who
/// received, read and acknowledged each notification.
///
/// An employee only ever sees deliveries that were actually sent to
/// them (Status = Sent); every query is filtered by their employee id.
/// </summary>
public class EmployeeNotificationService(AppDbContext db)
{
    public const int MaxPageSize = 100;

    public async Task<MyNotificationListResponse> GetInboxAsync(
        Guid employeeId,
        int page,
        int pageSize,
        bool unreadOnly,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

        var mine = db.Deliveries
            .AsNoTracking()
            .Where(x => x.EmployeeId == employeeId &&
                        x.Status == DeliveryStatus.Sent);

        var total = await mine.CountAsync(ct);

        var unread = await mine.CountAsync(
            x => x.ReadAt == null, ct);

        var filtered = unreadOnly
            ? mine.Where(x => x.ReadAt == null)
            : mine;

        var items = await filtered
            .OrderByDescending(x => x.SentAt)
            .ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new MyNotificationResponse(
                x.Id,
                x.CampaignId,
                x.Campaign.Title,
                x.Campaign.Content,
                x.SentAt ?? x.CreatedAt,
                x.ReadAt,
                x.AcknowledgedAt))
            .ToListAsync(ct);

        // "Delivered" = the notification reached the employee's inbox.
        // Recorded once, the first time it is fetched.
        var ids = items.Select(x => x.Id).ToList();

        if (ids.Count > 0)
        {
            var now = DateTime.UtcNow;

            await db.Deliveries
                .Where(x => ids.Contains(x.Id) &&
                            x.EmployeeId == employeeId &&
                            x.DeliveredAt == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.DeliveredAt,
                        (DateTime?)now), ct);
        }

        return new MyNotificationListResponse(
            total, unread, page, pageSize, items);
    }

    /// <summary>
    /// Marks the notification as read. Idempotent: the first read time
    /// is kept. Returns null if it is not this employee's notification.
    /// </summary>
    public async Task<MyNotificationResponse?> MarkReadAsync(
        Guid employeeId,
        Guid deliveryId,
        CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;

        await db.Deliveries
            .Where(x => x.Id == deliveryId &&
                        x.EmployeeId == employeeId &&
                        x.Status == DeliveryStatus.Sent &&
                        x.ReadAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.DeliveredAt,
                    x => x.DeliveredAt ?? (DateTime?)now)
                .SetProperty(x => x.ReadAt, (DateTime?)now), ct);

        return await GetAsync(employeeId, deliveryId, ct);
    }

    /// <summary>
    /// Records the employee's explicit confirmation. Acknowledging also
    /// counts as reading. Idempotent.
    /// </summary>
    public async Task<MyNotificationResponse?> AcknowledgeAsync(
        Guid employeeId,
        Guid deliveryId,
        CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;

        await db.Deliveries
            .Where(x => x.Id == deliveryId &&
                        x.EmployeeId == employeeId &&
                        x.Status == DeliveryStatus.Sent &&
                        x.AcknowledgedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.DeliveredAt,
                    x => x.DeliveredAt ?? (DateTime?)now)
                .SetProperty(x => x.ReadAt,
                    x => x.ReadAt ?? (DateTime?)now)
                .SetProperty(x => x.AcknowledgedAt,
                    (DateTime?)now), ct);

        return await GetAsync(employeeId, deliveryId, ct);
    }

    private async Task<MyNotificationResponse?> GetAsync(
        Guid employeeId,
        Guid deliveryId,
        CancellationToken ct)
    {
        return await db.Deliveries
            .AsNoTracking()
            .Where(x => x.Id == deliveryId &&
                        x.EmployeeId == employeeId &&
                        x.Status == DeliveryStatus.Sent)
            .Select(x => new MyNotificationResponse(
                x.Id,
                x.CampaignId,
                x.Campaign.Title,
                x.Campaign.Content,
                x.SentAt ?? x.CreatedAt,
                x.ReadAt,
                x.AcknowledgedAt))
            .FirstOrDefaultAsync(ct);
    }
}
