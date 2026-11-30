namespace Notification.Contracts.Campaigns;

public record CampaignDetailResponse(
    Guid Id,
    string Title,
    string Content,
    string Status,
    DateTime CreatedAt,
    DateTime? StartedAt,
    DateTime? CompletedAt,
    CampaignStatisticsResponse Statistics
);
