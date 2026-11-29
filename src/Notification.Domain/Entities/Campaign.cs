using Notification.Domain.Enums;

namespace Notification.Domain.Entities;

public class Campaign
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Title { get; set; } = string.Empty;

    public string Content { get; set; } = string.Empty;

    public CampaignStatus Status { get; set; }
        = CampaignStatus.Draft;

    public DateTime CreatedAt { get; set; }
        = DateTime.UtcNow;

    public DateTime? StartedAt { get; set; }

    public DateTime? CompletedAt { get; set; }

    public ICollection<Delivery> Deliveries { get; set; }
        = new List<Delivery>();
}
