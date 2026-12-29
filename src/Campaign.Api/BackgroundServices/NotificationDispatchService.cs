using Microsoft.EntityFrameworkCore;
using Notification.Contracts.Messaging;
using Notification.Infrastructure.Data;
using Notification.Infrastructure.Messaging;

namespace Campaign.Api.BackgroundServices;

/// <summary>
/// Outbox dispatcher: moves pending outbox rows to RabbitMQ.
/// Several API instances may run it at the same time; each one locks
/// the rows it is publishing, so no row is picked up twice.
/// </summary>
public sealed class NotificationDispatchService(
    IServiceScopeFactory scopeFactory,
    INotificationPublisher publisher,
    IConfiguration configuration,
    ILogger<NotificationDispatchService> logger)
    : BackgroundService
{
    private readonly int _batchSize = Math.Clamp(
        configuration.GetValue("Outbox:BatchSize", 200), 1, 5000);

    private readonly TimeSpan _idleDelay = TimeSpan.FromMilliseconds(
        Math.Clamp(
            configuration.GetValue("Outbox:PollMilliseconds", 1000),
            100, 60_000));

    private static readonly TimeSpan ErrorDelay =
        TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "Notification dispatcher started (batch size {BatchSize}).",
            _batchSize);

        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = _idleDelay;

            try
            {
                var outcome = await DispatchBatchAsync(stoppingToken);

                // A full batch means more rows are probably waiting:
                // continue immediately instead of sleeping.
                if (outcome == BatchOutcome.Full)
                    continue;

                if (outcome == BatchOutcome.PublishFailed)
                    delay = ErrorDelay;
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(
                    ex,
                    "Notification dispatcher failed.");

                delay = ErrorDelay;
            }

            try
            {
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        logger.LogInformation(
            "Notification dispatcher stopped.");
    }

    private enum BatchOutcome { Idle, Partial, Full, PublishFailed }

    private async Task<BatchOutcome> DispatchBatchAsync(
        CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();

        var db = scope.ServiceProvider
            .GetRequiredService<AppDbContext>();

        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        var now = DateTime.UtcNow;
        var batchSize = _batchSize;

        // FOR UPDATE SKIP LOCKED: rows another dispatcher instance is
        // working on are skipped instead of being published twice. The
        // locks are held until this transaction ends.
        var messages = await db.OutboxMessages
            .FromSqlInterpolated($"""
                SELECT *
                FROM outbox_messages
                WHERE "PublishedAt" IS NULL
                  AND "NextAttemptAt" <= {now}
                ORDER BY "CreatedAt", "Id"
                LIMIT {batchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(ct);

        if (messages.Count == 0)
            return BatchOutcome.Idle;

        foreach (var message in messages)
        {
            message.AttemptCount++;
        }

        var jobs = messages.Select(message =>
            new NotificationJob(
                message.DeliveryId,
                message.CampaignId,
                message.EmployeeId,
                message.CreatedAt
            )).ToArray();

        try
        {
            await publisher.PublishAsync(jobs, ct);
        }
        catch (OperationCanceledException)
            when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            foreach (var message in messages)
            {
                var error = ex.Message;

                message.ErrorMessage = error.Length > 2000
                    ? error[..2000]
                    : error;

                var retrySeconds = Math.Min(
                    60,
                    Math.Pow(
                        2,
                        Math.Min(message.AttemptCount, 6)));

                message.NextAttemptAt =
                    DateTime.UtcNow.AddSeconds(retrySeconds);
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            logger.LogWarning(
                ex,
                "Failed to publish {Count} notification jobs. Will retry.",
                messages.Count);

            return BatchOutcome.PublishFailed;
        }

        foreach (var message in messages)
        {
            message.PublishedAt = DateTime.UtcNow;
            message.ErrorMessage = null;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        logger.LogInformation(
            "Published {Count} notification jobs successfully.",
            messages.Count);

        return messages.Count >= batchSize
            ? BatchOutcome.Full
            : BatchOutcome.Partial;
    }
}
