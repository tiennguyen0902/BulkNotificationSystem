using System.Text.Json;
using Notification.Contracts.Messaging;
using Notification.Infrastructure.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Notification.Worker;

public sealed class NotificationConsumer(
    RabbitMqOptions rabbit,
    WorkerOptions options,
    IServiceScopeFactory scopeFactory,
    ILogger<NotificationConsumer> logger) : BackgroundService
{
    private static readonly TimeSpan ReconnectDelay =
        TimeSpan.FromSeconds(5);

    // Pause before a job that hit an unexpected error (database down,
    // ...) goes back to the queue, so it cannot spin in a tight loop.
    private static readonly TimeSpan FailureDelay =
        TimeSpan.FromSeconds(5);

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
                logger.LogError(ex,
                    "RabbitMQ consumer stopped; reconnecting in {Delay}s.",
                    ReconnectDelay.TotalSeconds);

                try { await Task.Delay(ReconnectDelay, ct); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task ConsumeAsync(CancellationToken ct)
    {
        var concurrency = (ushort)options.Concurrency;

        var factory = new ConnectionFactory
        {
            HostName = rabbit.HostName,
            Port = rabbit.Port,
            UserName = rabbit.UserName,
            Password = rabbit.Password,
            VirtualHost = rabbit.VirtualHost,
            AutomaticRecoveryEnabled = false, // outer loop reconnects
            // Without this the client handles one message at a time per
            // channel, no matter how large the prefetch is.
            ConsumerDispatchConcurrency = concurrency
        };

        await using var connection = await factory.CreateConnectionAsync(ct);

        await using var channel = await connection.CreateChannelAsync(
            cancellationToken: ct);

        // Separate channel for parking malformed messages, so publishing
        // never interleaves with acks on the consuming channel.
        await using var deadChannel = await connection.CreateChannelAsync(
            cancellationToken: ct);

        var deadGate = new SemaphoreSlim(1, 1);

        await channel.ExchangeDeclareAsync(RabbitMqTopology.ExchangeName,
            ExchangeType.Direct, durable: true, cancellationToken: ct);
        await channel.QueueDeclareAsync(RabbitMqTopology.QueueName,
            durable: true, exclusive: false, autoDelete: false,
            cancellationToken: ct);
        await channel.QueueBindAsync(RabbitMqTopology.QueueName,
            RabbitMqTopology.ExchangeName, RabbitMqTopology.RoutingKey,
            cancellationToken: ct);

        await deadChannel.QueueDeclareAsync(RabbitMqTopology.DeadQueueName,
            durable: true, exclusive: false, autoDelete: false,
            cancellationToken: ct);

        await channel.BasicQosAsync(0, concurrency, false, ct);

        // Either the connection or just the consuming channel can die
        // (for example on a broker-side channel error). Both must
        // trigger a reconnect, otherwise the worker would sit idle.
        var lost = new TaskCompletionSource<string>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        connection.ConnectionShutdownAsync += (_, e) =>
        {
            lost.TrySetResult($"Connection shut down: {e.ReplyText}");
            return Task.CompletedTask;
        };

        channel.ChannelShutdownAsync += (_, e) =>
        {
            lost.TrySetResult($"Channel shut down: {e.ReplyText}");
            return Task.CompletedTask;
        };

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, ea) =>
            HandleAsync(channel, deadChannel, deadGate, ea, ct);

        await channel.BasicConsumeAsync(RabbitMqTopology.QueueName,
            autoAck: false, consumer: consumer, cancellationToken: ct);

        logger.LogInformation(
            "Worker consuming {Queue} with concurrency {Concurrency}.",
            RabbitMqTopology.QueueName, concurrency);

        await Task.WhenAny(lost.Task, Task.Delay(Timeout.Infinite, ct));
        ct.ThrowIfCancellationRequested();
        throw new InvalidOperationException(await lost.Task);
    }

    private async Task HandleAsync(
        IChannel channel,
        IChannel deadChannel,
        SemaphoreSlim deadGate,
        BasicDeliverEventArgs ea,
        CancellationToken ct)
    {
        try
        {
            var job = TryParse(ea.Body);

            if (job is null)
            {
                await ParkMalformedAsync(
                    channel, deadChannel, deadGate, ea, ct);
                return;
            }

            await using var scope = scopeFactory.CreateAsyncScope();

            var processor = scope.ServiceProvider
                .GetRequiredService<DeliveryProcessor>();

            // Every outcome is final for this message: retries are
            // scheduled in the database (outbox), not by requeueing.
            await processor.ProcessAsync(job, ct);

            await channel.BasicAckAsync(ea.DeliveryTag, false, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown: leave unacked so the broker redelivers it.
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Job handling failed; requeueing in {Delay}s.",
                FailureDelay.TotalSeconds);

            try
            {
                await Task.Delay(FailureDelay, ct);
                await channel.BasicNackAsync(
                    ea.DeliveryTag, false, true, ct);
            }
            catch (Exception)
            {
                // Channel is gone or we are shutting down. The broker
                // returns unacked messages to the queue by itself.
            }
        }
    }

    private static NotificationJob? TryParse(ReadOnlyMemory<byte> body)
    {
        try
        {
            var job = JsonSerializer.Deserialize<NotificationJob>(body.Span);

            return job is null || job.DeliveryId == Guid.Empty
                ? null
                : job;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// A message that can never be processed is moved to a separate
    /// queue for inspection instead of being silently dropped.
    /// </summary>
    private async Task ParkMalformedAsync(
        IChannel channel,
        IChannel deadChannel,
        SemaphoreSlim deadGate,
        BasicDeliverEventArgs ea,
        CancellationToken ct)
    {
        // The delivery buffer is only valid while this handler runs.
        var body = ea.Body.ToArray();

        logger.LogError(
            "Malformed message ({Bytes} bytes) moved to {Queue}.",
            body.Length, RabbitMqTopology.DeadQueueName);

        var properties = new BasicProperties
        {
            Persistent = true,
            ContentType = ea.BasicProperties.ContentType,
            MessageId = ea.BasicProperties.MessageId
        };

        await deadGate.WaitAsync(ct);

        try
        {
            await deadChannel.BasicPublishAsync(
                exchange: string.Empty,
                routingKey: RabbitMqTopology.DeadQueueName,
                mandatory: false,
                basicProperties: properties,
                body: body,
                cancellationToken: ct);
        }
        finally
        {
            deadGate.Release();
        }

        await channel.BasicAckAsync(ea.DeliveryTag, false, ct);
    }
}
