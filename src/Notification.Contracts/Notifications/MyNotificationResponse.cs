namespace Notification.Contracts.Notifications;

/// <summary>One notification as the receiving employee sees it.</summary>
public record MyNotificationResponse(
    Guid Id,
    Guid CampaignId,
    string Title,
    string Content,
    DateTime SentAt,
    DateTime? ReadAt,
    DateTime? AcknowledgedAt
);
