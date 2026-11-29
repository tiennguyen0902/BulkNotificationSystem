using Notification.Domain.Enums;

namespace Notification.Domain.Entities;

public class Delivery
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid CampaignId { get; set; }

    public Guid EmployeeId { get; set; }

    public DeliveryStatus Status { get; set; }
        = DeliveryStatus.Pending;

    public int AttemptCount { get; set; }

    public string? ErrorMessage { get; set; }

    public DateTime CreatedAt { get; set; }
        = DateTime.UtcNow;

    public DateTime? SentAt { get; set; }

    public DateTime? DeliveredAt { get; set; }

    public DateTime? ReadAt { get; set; }

    public DateTime? AcknowledgedAt { get; set; }

    public Campaign Campaign { get; set; } = null!;

    public Employee Employee { get; set; } = null!;
}
