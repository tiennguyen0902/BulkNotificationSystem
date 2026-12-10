namespace Notification.Contracts.Messaging;

public record NotificationJob(
    Guid DeliveryId,
    Guid CampaignId,
    Guid EmployeeId,
    DateTime CreatedAt
);
