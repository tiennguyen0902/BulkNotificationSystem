namespace Notification.Contracts.Campaigns;

public record StartCampaignResponse(
    Guid CampaignId,
    string Status,
    int TotalJobs,
    DateTime StartedAt
);
