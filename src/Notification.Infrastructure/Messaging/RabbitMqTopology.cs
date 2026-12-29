namespace Notification.Infrastructure.Messaging;

public static class RabbitMqTopology
{
    public const string ExchangeName =
        "notification.exchange";

    public const string QueueName =
        "notification.jobs";

    public const string RoutingKey =
        "notification.send";

    /// <summary>
    /// Parking queue for messages that can never be processed
    /// (malformed body). Kept for inspection instead of being dropped.
    /// </summary>
    public const string DeadQueueName =
        "notification.jobs.dead";
}
