namespace DbDataKit.State;

/// <summary>How somebody proved who they are.</summary>
public static class CredentialMethods
{
    public const string Windows = "Windows";
    public const string Passkey = "Passkey";
}

/// <param name="Email">For git attribution. Null where the method does not supply one.</param>
/// <param name="EmailKey">The normalised form of <paramref name="Email"/> (<see cref="AccountKey"/>) when its source vouches for it: an administrator entered it, the domain gave it as the UPN, or the identity home's verified id token carried it.
/// It is what two ways of signing in are matched on, and what is unique. Null means the address, if any, is a claim nobody checked and is never matched on.</param>
public sealed record UserRecord(
    string Id, string DisplayName, string? Email, bool Enabled, DateTimeOffset CreatedAtUtc, string? EmailKey = null)
{
    /// <summary>Whether <see cref="Email"/> is one this installation may link accounts on.</summary>
    public bool EmailVerified => EmailKey is not null;
}

/// <summary>An address that another account already holds (the key is unique), or that is not an address at all. The message is meant to be shown to the person or administrator, and never names a secret.</summary>
public sealed class AccountConflictException(string message, string? otherUserId = null, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>The account that already holds the address; null when the refusal is about the address itself.</summary>
    public string? OtherUserId { get; } = otherUserId;
}

/// <param name="Subject">A Windows SID, or a passkey's credential id. What a sign-in is looked up by.</param>
/// <param name="Secret">A passkey's **public** key. Null for Windows, which stores no material at all.</param>
public sealed record UserCredentialRecord(
    string Id, string UserId, string Method, string Subject, string? Secret, string? Label,
    DateTimeOffset CreatedAtUtc, DateTimeOffset? LastUsedAtUtc);
