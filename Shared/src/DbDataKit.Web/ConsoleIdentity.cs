namespace DbDataKit.Web.Trust;

/// <summary>
/// Who a console is to the servers it manages: its id (the issuer of its tokens), the key that signs them, and the signer's word for that key
/// (<see cref="ManagementKey"/>, a <c>management-key/1</c> text), which every token carries so a server takes the key. The console keeps the key in
/// memory only and asks the signer for a new one every 40 minutes.
/// Design: docs/suite-trust.md#the-consoles-management-key
/// </summary>
public sealed record ConsoleIdentity(string Id, ConsoleSigningKey Key)
{
    /// <summary>The key signed by the suite's signer for an hour (<see cref="DbDataKit.Trust.ManagementKey"/>); null for a test's console whose server checks keys another way.</summary>
    public string? ManagementKey { get; init; }

    public ConsoleTokenIssuer Issuer(TimeProvider? clock = null) => new(Id, Key, clock, ManagementKey);
}
