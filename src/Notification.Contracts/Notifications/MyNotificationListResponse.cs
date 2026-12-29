namespace Notification.Contracts.Notifications;

public record MyNotificationListResponse(
    int Total,
    int Unread,
    int Page,
    int PageSize,
    List<MyNotificationResponse> Items
);
