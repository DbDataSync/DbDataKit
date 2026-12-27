using DbDataKit.State.Api;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>
/// Who the console is to the servers, and what signs for it: its id, its identity for tokens with the management key the signer signed for the hour,
/// and the signer of the versions it deploys. The console holds no key of its own that outlives its process: <see cref="ConsoleSuiteTrust"/> asks the
/// suite's signer for each.
/// Design: docs/suite-trust.md#the-consoles-management-key
/// </summary>
public interface IConsoleKeys
{
    /// <summary>The console's id: the issuer of its tokens and the owner of what it deploys.</summary>
    Task<string> IdAsync(CancellationToken ct = default);

    /// <summary>The console's identity for a token or an approval it signs now.</summary>
    Task<ConsoleIdentity> IdentityAsync(CancellationToken ct = default);

    /// <summary>What signs a version the console deploys: the signer's publisher key.</summary>
    VersionSigner Versions { get; }
}

/// <summary>An identity and a publisher key given whole: a test's console, whose servers take its key another way.</summary>
public sealed class FixedConsoleKeys(ConsoleIdentity identity, ConsoleSigningKey? publisher = null) : IConsoleKeys
{
    public Task<string> IdAsync(CancellationToken ct = default) => Task.FromResult(identity.Id);

    public Task<ConsoleIdentity> IdentityAsync(CancellationToken ct = default) => Task.FromResult(identity);

    public VersionSigner Versions { get; } = DefinitionSigning.With(publisher ?? ConsoleSigningKey.Generate());
}
