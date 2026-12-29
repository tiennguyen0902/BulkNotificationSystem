namespace Notification.Worker;

/// <summary>Tuning knobs, bound from the "Worker" config section.</summary>
public sealed class WorkerOptions
{
    public const string SectionName = "Worker";

    /// <summary>
    /// How many jobs one worker instance handles at the same time.
    /// Also used as the RabbitMQ prefetch count.
    /// </summary>
    public int Concurrency { get; set; } = 10;

    /// <summary>
    /// How long a claimed delivery stays locked to this worker. Must be
    /// comfortably longer than one send. If the worker dies, the
    /// delivery becomes claimable again after this time.
    /// </summary>
    public int LeaseSeconds { get; set; } = 60;

    /// <summary>
    /// Delay before the first retry of a failed send. Each further retry
    /// waits three times longer (5s, 15s, ...).
    /// </summary>
    public int RetryBaseDelaySeconds { get; set; } = 5;

    public void EnsureValid()
    {
        if (Concurrency is < 1 or > 1000)
            throw new InvalidOperationException(
                "Worker:Concurrency must be between 1 and 1000.");

        if (LeaseSeconds < 5)
            throw new InvalidOperationException(
                "Worker:LeaseSeconds must be at least 5.");

        if (RetryBaseDelaySeconds < 0)
            throw new InvalidOperationException(
                "Worker:RetryBaseDelaySeconds cannot be negative.");
    }
}
