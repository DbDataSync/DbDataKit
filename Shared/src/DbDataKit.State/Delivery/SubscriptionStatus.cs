namespace DbDataKit.State;

/// <summary>
/// What a delivery subscription is doing, as its row holds it (<see cref="DeliveryModule.SubscriptionStatuses"/> lists them). The console's screen
/// reads the same words from <c>delivery.ts</c>.
/// </summary>
public static class SubscriptionStatus
{
    /// <summary>It runs on its schedule; it has a next time.</summary>
    public const string Active = "active";

    /// <summary>A person stopped it for now; resuming runs it again.</summary>
    public const string Paused = "paused";

    /// <summary>It stopped by itself (its view is gone, its owner may no longer see it); the detail says why.</summary>
    public const string Stopped = "stopped";
}
