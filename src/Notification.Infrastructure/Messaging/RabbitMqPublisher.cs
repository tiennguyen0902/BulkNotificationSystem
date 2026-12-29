using System.Text.Json;
using Notification.Contracts.Messaging;
using RabbitMQ.Client;

namespace Notification.Infrastructure.Messaging;

/// <summary>
/// Publishes jobs with publisher confirms over one long-lived
/// connection. The connection is opened lazily, reused for every batch
/// and rebuilt after any failure.
/// </summary>
public sealed class RabbitMqPublisher(
    RabbitMqOptions options)
    : INotificationPublisher, IAsyncDisposable
{
    // One channel is not safe for concurrent publishers.
    private readonly SemaphoreSlim _gate = new(1, 1);

    private IConnection? _connection;

    private IChannel? _channel;

    public async Task PublishAsync(
        IReadOnlyCollection<NotificationJob> jobs,
        CancellationToken ct = default)
    {
        if (jobs.Count == 0)
            return;

        await _gate.WaitAsync(ct);

        try
        {
            var channel = await GetChannelAsync(ct);

            try
            {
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

                    // Completes only when the broker has confirmed
                    // the message; throws if it was nacked or returned.
                    await channel.BasicPublishAsync(
                        exchange: RabbitMqTopology.ExchangeName,
                        routingKey: RabbitMqTopology.RoutingKey,
                        mandatory: true,
                        basicProperties: properties,
                        body: body,
                        cancellationToken: ct);
                }
            }
            catch
            {
                // Unknown channel state: start clean next time.
                await ResetAsync();
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IChannel> GetChannelAsync(
        CancellationToken ct)
    {
        if (_connection is { IsOpen: true } &&
            _channel is { IsOpen: true })
        {
            return _channel;
        }

        await ResetAsync();

        var factory = new ConnectionFactory
        {
            HostName = options.HostName,
            Port = options.Port,
            UserName = options.UserName,
            Password = options.Password,
            VirtualHost = options.VirtualHost,
            // Reconnecting is handled here, on the next publish.
            AutomaticRecoveryEnabled = false
        };

        try
        {
            _connection =
                await factory.CreateConnectionAsync(ct);

            var channelOptions = new CreateChannelOptions(
                publisherConfirmationsEnabled: true,
                publisherConfirmationTrackingEnabled: true);

            var channel =
                await _connection.CreateChannelAsync(
                    channelOptions, ct);

            _channel = channel;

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

            return channel;
        }
        catch
        {
            await ResetAsync();
            throw;
        }
    }

    private async Task ResetAsync()
    {
        var channel = _channel;
        var connection = _connection;

        _channel = null;
        _connection = null;

        if (channel is not null)
        {
            try { await channel.DisposeAsync(); }
            catch { /* already broken */ }
        }

        if (connection is not null)
        {
            try { await connection.DisposeAsync(); }
            catch { /* already broken */ }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await ResetAsync();
        _gate.Dispose();
    }
}
