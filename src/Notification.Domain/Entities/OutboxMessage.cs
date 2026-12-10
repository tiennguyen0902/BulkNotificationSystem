namespace Notification.Domain.Entities;

public class OutboxMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid DeliveryId { get; set; }

    public Guid CampaignId { get; set; }

    public Guid EmployeeId { get; set; }

    public DateTime CreatedAt { get; set; }
        = DateTime.UtcNow;

    public DateTime? PublishedAt { get; set; }

    public int AttemptCount { get; set; }

    public string? ErrorMessage { get; set; }

    public DateTime NextAttemptAt { get; set; }
        = DateTime.UtcNow;

    public Delivery Delivery { get; set; } = null!;
}
