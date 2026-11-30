namespace Notification.Contracts.Campaigns;

public record DeliveryResponse(
    Guid Id,
    Guid EmployeeId,
    string EmployeeCode,
    string FullName,
    string Email,
    string DepartmentName,
    string Status,
    int AttemptCount,
    string? ErrorMessage,
    DateTime CreatedAt,
    DateTime? SentAt,
    DateTime? DeliveredAt,
    DateTime? ReadAt,
    DateTime? AcknowledgedAt
);
