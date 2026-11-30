namespace Notification.Contracts.Campaigns;

public record CampaignStatisticsResponse(
    int TotalRecipients,
    int Pending,
    int Processing,
    int Sent,
    int Failed,
    int Delivered,
    int Read,
    int Unread,
    int Acknowledged,
    double ReadRate,
    double Progress
);
