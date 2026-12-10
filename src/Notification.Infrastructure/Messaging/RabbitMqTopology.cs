namespace Notification.Infrastructure.Messaging;

public static class RabbitMqTopology
{
    public const string ExchangeName =
        "notification.exchange";

    public const string QueueName =
        "notification.jobs";

    public const string RoutingKey =
        "notification.send";
}
