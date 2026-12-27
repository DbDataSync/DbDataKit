namespace DbDataKit.Config.Git;

/// <summary>
/// Identity a config-write commit is attributed to. Supplied by the caller on every write rather
/// than fixed inside DbDataKit.Sync.Core, since who the "acting user" is depends on the caller's
/// sign-in; a caller with no signed-in person (the TaskRunner, say) passes a fixed system identity.
/// </summary>
public sealed record GitAuthor(string Name, string Email);
