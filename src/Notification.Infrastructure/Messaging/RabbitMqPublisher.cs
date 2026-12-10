using System.Text.Json;
using Notification.Contracts.Messaging;
using RabbitMQ.Client;

namespace Notification.Infrastructure.Messaging;

public sealed class RabbitMqPublisher(
    RabbitMqOptions options) : INotificationPublisher
{
    public async Task PublishAsync(
        IReadOnlyCollection<NotificationJob> jobs,
        CancellationToken ct = default)
    {
        if (jobs.Count == 0)
            return;

        var factory = new ConnectionFactory
        {
            HostName = options.HostName,
            Port = options.Port,
            UserName = options.UserName,
            Password = options.Password,
            VirtualHost = options.VirtualHost
        };

        await using var connection =
            await factory.CreateConnectionAsync(ct);

        var channelOptions = new CreateChannelOptions(
            publisherConfirmationsEnabled: true,
            publisherConfirmationTrackingEnabled: true);

        await using var channel =
            await connection.CreateChannelAsync(
                channelOptions, ct);

        await channel.ExchangeDeclareAsync(
            exchange: RabbitMqTopology.ExchangeName,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            cancellationToken: ct);

        await channel.QueueDeclareAsync(
            queue: RabbitMqTopology.QueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: ct);

        await channel.QueueBindAsync(
            queue: RabbitMqTopology.QueueName,
            exchange: RabbitMqTopology.ExchangeName,
            routingKey: RabbitMqTopology.RoutingKey,
            cancellationToken: ct);

        foreach (var job in jobs)
        {
            var body =
                JsonSerializer.SerializeToUtf8Bytes(job);

            var properties = new BasicProperties
            {
                ContentType = "application/json",
                Persistent = true,
                MessageId = job.DeliveryId.ToString(),
                CorrelationId = job.CampaignId.ToString()
            };

            await channel.BasicPublishAsync(
                exchange: RabbitMqTopology.ExchangeName,
                routingKey: RabbitMqTopology.RoutingKey,
                mandatory: true,
                basicProperties: properties,
                body: body,
                cancellationToken: ct);
        }
    }
}
