namespace DbDataKit.State.Tests;

/// <summary>The schema of the older structure (one schema version for the whole database) that the store tests open when they name none.</summary>
public static class StateTestSchema
{
    /// <summary>The accounts, invites, notification feed and account keys every shared store needs.</summary>
    public static StateSchema Standard { get; } = new([IdentitySchema.Accounts, IdentitySchema.Invites, NotificationSchema.Feed, IdentitySchema.AccountKeys]);
}
