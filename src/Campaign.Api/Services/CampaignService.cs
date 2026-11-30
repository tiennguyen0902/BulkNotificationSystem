using Microsoft.EntityFrameworkCore;
using Notification.Contracts.Campaigns;
using Notification.Domain.Entities;
using Notification.Domain.Enums;
using Notification.Infrastructure.Data;

namespace Campaign.Api.Services;

public class CampaignService(AppDbContext db)
{
    public async Task<CampaignResponse> CreateAsync(
        CreateCampaignRequest request,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Title))
            throw new ArgumentException("Title is required.");

        if (request.Title.Trim().Length > 250)
            throw new ArgumentException("Title is too long.");

        if (string.IsNullOrWhiteSpace(request.Content))
            throw new ArgumentException("Content is required.");

        var recipientType = request.RecipientType?
            .Trim().ToLowerInvariant();

        var departmentIds = request.DepartmentIds?
            .Distinct().ToArray() ?? [];

        var employeeIds = request.EmployeeIds?
            .Distinct().ToArray() ?? [];

        var query = db.Employees
            .AsNoTracking()
            .Where(x => x.IsActive);

        switch (recipientType)
        {
            case "all":

                if (departmentIds.Length > 0 ||
                    employeeIds.Length > 0)
                    throw new ArgumentException(
                        "All mode does not accept recipient IDs.");

                break;

            case "department":

                if (departmentIds.Length == 0 ||
                    employeeIds.Length > 0)
                    throw new ArgumentException(
                        "Select valid department IDs.");

                var validDepartments = await db.Departments
                    .CountAsync(x =>
                        departmentIds.Contains(x.Id), ct);

                if (validDepartments != departmentIds.Length)
                    throw new ArgumentException(
                        "One or more departments do not exist.");

                query = query.Where(x =>
                    departmentIds.Contains(x.DepartmentId));

                break;

            case "employee":

                if (employeeIds.Length == 0 ||
                    departmentIds.Length > 0)
                    throw new ArgumentException(
                        "Select valid employee IDs.");

                var validEmployees = await query
                    .CountAsync(x =>
                        employeeIds.Contains(x.Id), ct);

                if (validEmployees != employeeIds.Length)
                    throw new ArgumentException(
                        "Invalid or inactive employees.");

                query = query.Where(x =>
                    employeeIds.Contains(x.Id));

                break;

            default:
                throw new ArgumentException(
                    "RecipientType must be All, Department or Employee.");
        }

        var recipients = await query
            .Select(x => x.Id)
            .Distinct()
            .ToListAsync(ct);

        if (recipients.Count == 0)
            throw new ArgumentException(
                "No active recipients found.");

        var campaign = new global::Notification.Domain.Entities.Campaign
        {
            Title = request.Title.Trim(),
            Content = request.Content.Trim(),
            Status = CampaignStatus.Draft
        };

        foreach (var employeeId in recipients)
        {
            campaign.Deliveries.Add(new Delivery
            {
                CampaignId = campaign.Id,
                EmployeeId = employeeId,
                Status = DeliveryStatus.Pending,
                AttemptCount = 0
            });
        }

        db.Campaigns.Add(campaign);

        await db.SaveChangesAsync(ct);

        return new CampaignResponse(
            campaign.Id,
            campaign.Title,
            campaign.Status.ToString(),
            recipients.Count,
            campaign.CreatedAt,
            campaign.StartedAt,
            campaign.CompletedAt
        );
    }

    public async Task<List<CampaignResponse>> GetAllAsync(
        CancellationToken ct = default)
    {
        return await db.Campaigns
            .AsNoTracking()
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => new CampaignResponse(
                x.Id,
                x.Title,
                x.Status.ToString(),
                x.Deliveries.Count,
                x.CreatedAt,
                x.StartedAt,
                x.CompletedAt
            ))
            .ToListAsync(ct);
    }

    public async Task<CampaignDetailResponse?> GetByIdAsync(
        Guid id,
        CancellationToken ct = default)
    {
        var campaign = await db.Campaigns
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        if (campaign is null)
            return null;

        var statistics = await GetStatisticsAsync(id, ct);

        return new CampaignDetailResponse(
            campaign.Id,
            campaign.Title,
            campaign.Content,
            campaign.Status.ToString(),
            campaign.CreatedAt,
            campaign.StartedAt,
            campaign.CompletedAt,
            statistics!
        );
    }

    public async Task<CampaignStatisticsResponse?> GetStatisticsAsync(
        Guid campaignId,
        CancellationToken ct = default)
    {
        var exists = await db.Campaigns
            .AnyAsync(x => x.Id == campaignId, ct);

        if (!exists)
            return null;

        var deliveries = await db.Deliveries
            .AsNoTracking()
            .Where(x => x.CampaignId == campaignId)
            .Select(x => new
            {
                x.Status,
                x.DeliveredAt,
                x.ReadAt,
                x.AcknowledgedAt
            })
            .ToListAsync(ct);

        var total = deliveries.Count;

        var pending = deliveries.Count(x =>
            x.Status == DeliveryStatus.Pending);

        var processing = deliveries.Count(x =>
            x.Status == DeliveryStatus.Processing);

        var sent = deliveries.Count(x =>
            x.Status == DeliveryStatus.Sent);

        var failed = deliveries.Count(x =>
            x.Status == DeliveryStatus.Failed);

        var delivered = deliveries.Count(x =>
            x.Status == DeliveryStatus.Sent &&
            x.DeliveredAt.HasValue);

        var read = deliveries.Count(x =>
            x.Status == DeliveryStatus.Sent &&
            x.ReadAt.HasValue);

        var unread = deliveries.Count(x =>
            x.Status == DeliveryStatus.Sent &&
            !x.ReadAt.HasValue);

        var acknowledged = deliveries.Count(x =>
            x.Status == DeliveryStatus.Sent &&
            x.AcknowledgedAt.HasValue);

        var readRate = total == 0
            ? 0
            : Math.Round((double)read / total * 100, 2);

        var progress = total == 0
            ? 0
            : Math.Round(
                (double)(sent + failed) / total * 100, 2);

        return new CampaignStatisticsResponse(
            total,
            pending,
            processing,
            sent,
            failed,
            delivered,
            read,
            unread,
            acknowledged,
            readRate,
            progress
        );
    }

    public async Task<List<DeliveryResponse>?> GetDeliveriesAsync(
        Guid campaignId,
        CancellationToken ct = default)
    {
        var exists = await db.Campaigns
            .AnyAsync(x => x.Id == campaignId, ct);

        if (!exists)
            return null;

        return await db.Deliveries
            .AsNoTracking()
            .Where(x => x.CampaignId == campaignId)
            .OrderBy(x => x.Employee.EmployeeCode)
            .Select(x => new DeliveryResponse(
                x.Id,
                x.EmployeeId,
                x.Employee.EmployeeCode,
                x.Employee.FullName,
                x.Employee.Email,
                x.Employee.Department.Name,
                x.Status.ToString(),
                x.AttemptCount,
                x.ErrorMessage,
                x.CreatedAt,
                x.SentAt,
                x.DeliveredAt,
                x.ReadAt,
                x.AcknowledgedAt
            ))
            .ToListAsync(ct);
    }
}

