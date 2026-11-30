namespace Notification.Contracts.Campaigns;

public record CampaignResponse(
    Guid Id,
    string Title,
    string Status,
    int TotalRecipients,
    DateTime CreatedAt,
    DateTime? StartedAt,
    DateTime? CompletedAt
);
