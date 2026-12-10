using System.Text.Json;
using Notification.Contracts.Messaging;
using Notification.Infrastructure.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Notification.Worker;

public sealed class NotificationConsumer(
    RabbitMqOptions options,
    IServiceScopeFactory scopeFactory,
    ILogger<NotificationConsumer> logger) : BackgroundService
{
    private const ushort Prefetch = 10;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await ConsumeAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "RabbitMQ connection lost; retrying in 5s.");
                try { await Task.Delay(TimeSpan.FromSeconds(5), ct); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task ConsumeAsync(CancellationToken ct)
    {
        var factory = new ConnectionFactory
        {
            HostName = options.HostName,
            Port = options.Port,
            UserName = options.UserName,
            Password = options.Password,
            VirtualHost = options.VirtualHost,
            AutomaticRecoveryEnabled = false // outer loop reconnects
        };

        await using var connection = await factory.CreateConnectionAsync(ct);
        await using var channel = await connection.CreateChannelAsync(
            cancellationToken: ct);

        await channel.ExchangeDeclareAsync(RabbitMqTopology.ExchangeName,
            ExchangeType.Direct, durable: true, cancellationToken: ct);
        await channel.QueueDeclareAsync(RabbitMqTopology.QueueName,
            durable: true, exclusive: false, autoDelete: false,
            cancellationToken: ct);
        await channel.QueueBindAsync(RabbitMqTopology.QueueName,
            RabbitMqTopology.ExchangeName, RabbitMqTopology.RoutingKey,
            cancellationToken: ct);

        await channel.BasicQosAsync(0, Prefetch, false, ct);

        var lost = new TaskCompletionSource();
        connection.ConnectionShutdownAsync += (_, _) =>
        {
            lost.TrySetResult();
            return Task.CompletedTask;
        };

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, ea) => HandleAsync(channel, ea, ct);

        await channel.BasicConsumeAsync(RabbitMqTopology.QueueName,
            autoAck: false, consumer: consumer, cancellationToken: ct);

        logger.LogInformation("Worker consuming {Queue}.",
            RabbitMqTopology.QueueName);

        await Task.WhenAny(lost.Task, Task.Delay(Timeout.Infinite, ct));
        ct.ThrowIfCancellationRequested();
        throw new InvalidOperationException("Connection shut down.");
    }

    private async Task HandleAsync(
        IChannel channel, BasicDeliverEventArgs ea, CancellationToken ct)
    {
        try
        {
            var job = JsonSerializer.Deserialize<NotificationJob>(ea.Body.Span);
            if (job is null)
            {
                // Poison message: drop, do not requeue.
                await channel.BasicNackAsync(ea.DeliveryTag, false, false, ct);
                return;
            }

            using var scope = scopeFactory.CreateScope();
            var processor = scope.ServiceProvider
                .GetRequiredService<DeliveryProcessor>();

            var result = await processor.ProcessAsync(job, ct);

            if (result == ProcessResult.Done)
                await channel.BasicAckAsync(ea.DeliveryTag, false, ct);
            else
                await channel.BasicNackAsync(ea.DeliveryTag, false, true, ct);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "Malformed message dropped.");
            await channel.BasicNackAsync(ea.DeliveryTag, false, false, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown: leave unacked so the broker redelivers it.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Job handling failed; requeueing.");
            await channel.BasicNackAsync(ea.DeliveryTag, false, true, ct);
        }
    }
}
