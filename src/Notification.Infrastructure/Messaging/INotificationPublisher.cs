using Notification.Contracts.Messaging;

namespace Notification.Infrastructure.Messaging;

public interface INotificationPublisher
{
    Task PublishAsync(
        IReadOnlyCollection<NotificationJob> jobs,
        CancellationToken ct = default);
}
