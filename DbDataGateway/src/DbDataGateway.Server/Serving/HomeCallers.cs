using DbDataKit.Identity;
using DbDataKit.Secrets;
using DbDataKit.State;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.Secrets;
using DbDataGateway.Server.State;
using Microsoft.Extensions.Options;

namespace DbDataGateway.Server.Serving;

/// <summary>
/// The identity home's people as this instance recognises them (plan 20 O08, plan 13a P13): one <see cref="StoreCallers"/>, shared by the store module and by the data clients (Flight SQL), so a personal access token, a home access token and the home's
/// groups are read in one place. The home's access tokens are checked against its signing keys, which the group's key (<see cref="GroupSessionKey"/>) opens; while this instance cannot open them (it waits for its join, or
/// the keys are still protected with the earlier secret) only personal access tokens work. Nothing is made here: the keys are looked at again after <see cref="Retry"/>.
/// </summary>
public sealed class HomeCallers(IOptionsMonitor<GatewayOptions> options, StateDatabase state, GroupSessionKey key, TimeProvider? time = null) : IDisposable
{
    /// <summary>How long a missing signing key is believed before this instance looks again.</summary>
    public static readonly TimeSpan Retry = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private StoreCallers? _callers;
    private DateTimeOffset _lookAgainAt;

    public void Dispose() => _gate.Dispose();

    public async ValueTask<StoreCallers> GetAsync(CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow();
        if (_callers is { } cached && now < _lookAgainAt) return cached;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            now = _time.GetUtcNow();
            if (_callers is { } again && now < _lookAgainAt) return again;
            var current = options.CurrentValue;
            var provider = Provider(current);
            _callers = new StoreCallers(state, () => GatewayStoreModule.ServerIdOf(options.CurrentValue, state), provider) { Development = current.Development };
            // keys that open stay open; while they do not, look again soon
            _lookAgainAt = provider is null ? now + Retry : DateTimeOffset.MaxValue;
            return _callers;
        }
        finally { _gate.Release(); }
    }

    private OpenIdProvider? Provider(GatewayOptions current)
    {
        if (!key.Usable) return null;
        var keys = new SigningKeys(state, key);
        try { _ = keys.Jwks(); }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
        catch (SecretConfigurationException) { return null; }
        var users = new IdentityUserStore(state);
        return new OpenIdProvider(state, users, new HomeDirectory(state), new OidcClients(state), keys,
            GatewayIdentityModule.PublicUrlOf(current, new DbDataGateway.Server.Tls.GatewayHostNames(Configuration.GatewayConfigFile.DirectoryIn(Hosting.GatewayHost.ResolveHostDirectory(current)))).AbsoluteUri);
    }
}
