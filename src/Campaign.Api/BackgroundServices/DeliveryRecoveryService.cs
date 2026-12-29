using Microsoft.EntityFrameworkCore;
using Notification.Domain;
using Notification.Domain.Enums;
using Notification.Infrastructure.Data;

namespace Campaign.Api.BackgroundServices;

/// <summary>
/// Safety net for everything that can go missing in a distributed run:
/// a worker that died while holding a delivery, a job that was lost on
/// the broker, a campaign whose last worker crashed before closing it.
///
/// Without it such a campaign would stay "Running" forever. Every step
/// is a guarded, idempotent UPDATE, so several API instances may run
/// this service at the same time.
/// </summary>
public sealed class DeliveryRecoveryService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<DeliveryRecoveryService> logger)
    : BackgroundService
{
    private const int ScanLimit = 500;

    private readonly TimeSpan _interval = TimeSpan.FromSeconds(
        Math.Clamp(
            configuration.GetValue("Recovery:IntervalSeconds", 15),
            1, 3600));

    // A job that was published this long ago and whose delivery is
    // still untouched is considered lost and is published again. Keep
    // it above the time a job normally waits in the queue.
    private readonly TimeSpan _pendingTimeout = TimeSpan.FromSeconds(
        Math.Clamp(
            configuration.GetValue(
                "Recovery:PendingTimeoutSeconds", 900),
            5, 86_400));

    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "Delivery recovery started (every {Interval}s, " +
            "lost-job timeout {Timeout}s).",
            _interval.TotalSeconds, _pendingTimeout.TotalSeconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_interval, stoppingToken);
                await RecoverAsync(stoppingToken);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Delivery recovery failed.");
            }
        }
    }

    private async Task RecoverAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();

        var db = scope.ServiceProvider
            .GetRequiredService<AppDbContext>();

        var failed = await FailExhaustedAsync(db, ct);
        var requeued = await RequeueLostAsync(db, ct);
        var closed = await CloseFinishedCampaignsAsync(db, ct);

        if (failed > 0 || requeued > 0 || closed > 0)
        {
            logger.LogWarning(
                "Recovery: {Failed} deliveries timed out, " +
                "{Requeued} jobs re-queued, {Closed} campaigns closed.",
                failed, requeued, closed);
        }
    }

    /// <summary>
    /// A worker died on the last allowed attempt: nothing will retry
    /// the delivery any more, so record it as Failed.
    /// </summary>
    private static async Task<int> FailExhaustedAsync(
        AppDbContext db, CancellationToken ct)
    {
        var now = DateTime.UtcNow;

        return await db.Deliveries
            .Where(x =>
                x.Status == DeliveryStatus.Processing &&
                x.LockedUntil != null &&
                x.LockedUntil < now &&
                x.AttemptCount >= DeliveryRules.MaxAttempts)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, DeliveryStatus.Failed)
                .SetProperty(x => x.LockedUntil, (DateTime?)null)
                .SetProperty(x => x.ErrorMessage,
                    "Processing timed out: the worker stopped " +
                    "before reporting a result."), ct);
    }

    /// <summary>
    /// Publishes the job again (through the outbox) when
    ///  - a worker's lease expired and no job was published since, or
    ///  - the job was published long ago and nobody picked it up.
    /// A duplicate job is harmless: the worker's claim skips it.
    /// </summary>
    private async Task<int> RequeueLostAsync(
        AppDbContext db, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var staleBefore = now - _pendingTimeout;

        var ids = await db.OutboxMessages
            .Where(o => o.PublishedAt != null &&
                (
                    // Worker died mid-processing.
                    (o.Delivery.Status == DeliveryStatus.Processing &&
                     o.Delivery.LockedUntil != null &&
                     o.Delivery.LockedUntil < now &&
                     o.PublishedAt < o.Delivery.LockedUntil)
                    ||
                    // Job lost before any worker claimed it.
                    (o.Delivery.Status == DeliveryStatus.Pending &&
                     o.PublishedAt < staleBefore)
                    ||
                    // Re-published after a dead worker, lost again.
                    (o.Delivery.Status == DeliveryStatus.Processing &&
                     (o.Delivery.LockedUntil == null ||
                      o.Delivery.LockedUntil < now) &&
                     o.PublishedAt < staleBefore)
                ))
            .OrderBy(o => o.PublishedAt)
            .Select(o => o.Id)
            .Take(ScanLimit)
            .ToListAsync(ct);

        if (ids.Count == 0)
            return 0;

        // PublishedAt guard: skip rows a worker has re-scheduled in the
        // meantime (those already have PublishedAt = null).
        return await db.OutboxMessages
            .Where(o => ids.Contains(o.Id) && o.PublishedAt != null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.PublishedAt, (DateTime?)null)
                .SetProperty(o => o.NextAttemptAt, now)
                .SetProperty(o => o.ErrorMessage, (string?)null), ct);
    }

    /// <summary>
    /// Closes running campaigns that have no open delivery left, for
    /// example after <see cref="FailExhaustedAsync"/> or when a worker
    /// crashed between its last delivery and closing the campaign.
    /// </summary>
    private static async Task<int> CloseFinishedCampaignsAsync(
        AppDbContext db, CancellationToken ct)
    {
        var campaignIds = await db.Campaigns
            .Where(c =>
                c.Status == CampaignStatus.Running &&
                !c.Deliveries.Any(d =>
                    d.Status == DeliveryStatus.Pending ||
                    d.Status == DeliveryStatus.Processing))
            .OrderBy(c => c.StartedAt)
            .Select(c => c.Id)
            .Take(ScanLimit)
            .ToListAsync(ct);

        var closed = 0;

        foreach (var campaignId in campaignIds)
        {
            if (await CampaignCompletion.CompleteIfFinishedAsync(
                    db, campaignId, ct))
            {
                closed++;
            }
        }

        return closed;
    }
}
