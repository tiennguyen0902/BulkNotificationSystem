namespace Notification.Domain;

/// <summary>
/// Rules shared by every service that touches deliveries
/// (Campaign API and Notification Worker must agree on them).
/// </summary>
public static class DeliveryRules
{
    /// <summary>
    /// How many times one delivery is attempted before it is
    /// marked Failed.
    /// </summary>
    public const int MaxAttempts = 3;
}
