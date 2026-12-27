using System.Text.Json;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;

namespace DbDataKit.Signer;

/// <summary>
/// The signer's publisher key: the Ed25519 key that signs the versions the console deploys to Runner and Gateway groups, and the public halves of the
/// keys it replaced. The published policy names them all (<see cref="Named"/>), so every group takes a version signed with the current key, and keeps
/// what a replaced key signed. Kept as one secret of the signer's store, the seed encrypted like any other secret.
/// Design: docs/publishing.md#who-signs-a-version
/// </summary>
internal sealed class SignerPublisher
{
    private sealed record Stored(string? Seed, DateTimeOffset Since, PolicyPublisher[]? Retired);

    private readonly ConsoleSigningKey _key;

    private SignerPublisher(ConsoleSigningKey key, DateTimeOffset since, IReadOnlyList<PolicyPublisher> retired)
    {
        _key = key;
        Current = new PolicyPublisher(key.Fingerprint, Base64Url.Encode(key.PublicKey), since);
        Retired = retired;
    }

    /// <summary>The key the signer signs with now.</summary>
    public PolicyPublisher Current { get; }

    /// <summary>The keys it replaced, oldest first.</summary>
    public IReadOnlyList<PolicyPublisher> Retired { get; }

    /// <summary>Every key the policy names: the current one first.</summary>
    public IReadOnlyList<PolicyPublisher> Named => [Current, .. Retired];

    public string KeyId => Current.KeyId;

    /// <summary>A new key made at <paramref name="now"/>, beside the keys it replaces.</summary>
    public static SignerPublisher Make(DateTimeOffset now, IReadOnlyList<PolicyPublisher> retired) => new(ConsoleSigningKey.Generate(), now, retired);

    /// <summary>The key in the secret <paramref name="text"/>; throws <see cref="InvalidDataException"/> naming <paramref name="name"/> when it is not one.</summary>
    public static SignerPublisher Load(string text, string name)
    {
        Stored? stored;
        try { stored = JsonSerializer.Deserialize<Stored>(text, SignerProtocol.Json); }
        catch (JsonException ex) { throw new InvalidDataException($"The signer's publisher key ({name}) in its secret store is not what the signer wrote: {ex.Message}", ex); }
        if (stored?.Seed is null || Base64Url.Decode(stored.Seed) is not { Length: ConsoleSigningKey.SeedLength } seed)
            throw new InvalidDataException($"The signer's publisher key ({name}) in its secret store has no 32-byte seed.");
        return new SignerPublisher(ConsoleSigningKey.FromSeed(seed), stored.Since, stored.Retired ?? []);
    }

    /// <summary>The text the signer keeps in its secret store.</summary>
    public string Export() => JsonSerializer.Serialize(new Stored(Base64Url.Encode(_key.ExportSeed()), Current.Since, [.. Retired]), SignerProtocol.Json);

    /// <summary>A version's message signed with the current key: <c>ed25519:&lt;key id&gt;:&lt;base64url signature&gt;</c>.</summary>
    public string Sign(byte[] message) => $"{VersionMessage.Scheme}:{_key.Fingerprint}:{Base64Url.Encode(_key.Sign(message))}";
}
