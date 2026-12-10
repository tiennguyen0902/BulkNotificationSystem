using Microsoft.EntityFrameworkCore;
using Notification.Contracts.Messaging;
using Notification.Infrastructure.Data;
using Notification.Infrastructure.Messaging;

namespace Campaign.Api.BackgroundServices;

public sealed class NotificationDispatchService(
    IServiceScopeFactory scopeFactory,
    INotificationPublisher publisher,
    ILogger<NotificationDispatchService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "Notification dispatcher started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DispatchBatchAsync(stoppingToken);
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
            }

            try
            {
                await Task.Delay(
                    TimeSpan.FromSeconds(2),
                    stoppingToken);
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

    private async Task DispatchBatchAsync(
        CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();

        var db = scope.ServiceProvider
            .GetRequiredService<AppDbContext>();

        var now = DateTime.UtcNow;

        var messages = await db.OutboxMessages
            .Where(x =>
                x.PublishedAt == null &&
                x.NextAttemptAt <= now)
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .Take(20)
            .ToListAsync(ct);

        if (messages.Count == 0)
            return;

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

            logger.LogWarning(
                ex,
                "Failed to publish {Count} notification jobs. Will retry.",
                messages.Count);

            return;
        }

        foreach (var message in messages)
        {
            message.PublishedAt = DateTime.UtcNow;
            message.ErrorMessage = null;
        }

        await db.SaveChangesAsync(ct);

        logger.LogInformation(
            "Published {Count} notification jobs successfully.",
            messages.Count);
    }
}
