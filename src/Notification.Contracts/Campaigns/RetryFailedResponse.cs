namespace Notification.Contracts.Campaigns;

public record RetryFailedResponse(
    Guid CampaignId,
    string Status,
    int RequeuedJobs
);
