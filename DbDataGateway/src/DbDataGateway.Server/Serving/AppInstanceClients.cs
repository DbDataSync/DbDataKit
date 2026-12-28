using DbDataKit.Apps;
using DbDataKit.Identity;
using DbDataKit.State;

namespace DbDataGateway.Server.Serving;

/// <summary>
/// The identity home's OpenID client of each app instance (plan 26 AP19): one public PKCE client per instance, registered when the instance is saved and removed when it is retired, so the home can make the instance's access token
/// (<see cref="AppInstanceGrants"/> says what the approved manifest allows). A client for an instance that has none is also made when the apps module starts, which covers an instance saved with the offline command or at another
/// instance of the group. The redirect URIs are the apps host's callback, which every instance shares, and the callback of each name bound to the instance.
/// </summary>
public static class AppInstanceClients
{
    /// <summary>The path the apps host is under at <paramref name="appsPublicUrl"/>: the path of the address, <c>/apps</c> for an address with none.</summary>
    public static string PrefixOf(Uri appsPublicUrl) => appsPublicUrl.AbsolutePath.TrimEnd('/') is { Length: > 0 } path ? path : AppsPaths.Default;

    /// <summary>The redirect URI of every instance's client: the apps host's callback on its public address, under the path the host is mounted at (<c>/-/apps</c> on the public listener).</summary>
    public static string CallbackOf(Uri appsPublicUrl) => appsPublicUrl.GetLeftPart(UriPartial.Authority) + PrefixOf(appsPublicUrl) + "/-/callback";

    /// <summary>Makes the instance's client when it has none. Returns whether one was made.</summary>
    public static bool Ensure(OidcClients clients, string instance, string callback)
    {
        if (clients.AppClientOf(instance) is not null) return false;
        clients.RegisterApp(instance, [callback]);
        return true;
    }

    /// <summary>The redirect URI of a name bound to an instance: the name's own callback, on the apps host's public port.</summary>
    public static string CallbackOfName(string host, Uri appsPublicUrl) =>
        new UriBuilder(Uri.UriSchemeHttps, host, appsPublicUrl.IsDefaultPort ? -1 : appsPublicUrl.Port, PrefixOf(appsPublicUrl) + "/-/callback").Uri.AbsoluteUri;

    /// <summary>
    /// Makes the client's redirect URIs the instance's: the apps host's callback and the callback of each name bound to it (<paramref name="namesOf"/>), so a binding added is a redirect URI of the instance's client and one removed is gone. When the
    /// apps host signs people in with a client of its own that this home holds (<paramref name="hostClientId"/>), the names' callbacks are added to it too (a person signs in through it), and the ones this instance no longer has are taken off unless
    /// another instance still binds them. A host client the home does not hold (a home elsewhere) is not touched: its redirect URIs are the administrator's.
    /// </summary>
    public static IReadOnlyList<string> SyncRedirects(OidcClients clients, string instance, Func<string, IReadOnlyList<string>> namesOf, Uri appsPublicUrl, string? hostClientId, IEnumerable<string> all)
    {
        var primary = CallbackOf(appsPublicUrl);
        var wanted = new List<string> { primary };
        foreach (var name in namesOf(instance))
        {
            var callback = CallbackOfName(name, appsPublicUrl);
            if (!wanted.Contains(callback, StringComparer.Ordinal)) wanted.Add(callback);
        }
        Ensure(clients, instance, primary);
        var own = clients.AppClientOf(instance)!;
        var removed = own.RedirectUris.Except(wanted, StringComparer.Ordinal).ToList();
        if (!own.RedirectUris.SequenceEqual(wanted, StringComparer.Ordinal)) clients.SetRedirectUris(own.ClientId, wanted);
        if (!string.IsNullOrWhiteSpace(hostClientId) && clients.Find(hostClientId) is { } host)
        {
            var stillBound = all.Where(o => o != instance).SelectMany(o => namesOf(o).Select(n => CallbackOfName(n, appsPublicUrl))).ToHashSet(StringComparer.Ordinal);
            var next = host.RedirectUris.Where(u => u.Length > 0 && (!removed.Contains(u, StringComparer.Ordinal) || stillBound.Contains(u) || u == primary)).ToList();
            foreach (var callback in wanted.Where(c => !next.Contains(c, StringComparer.Ordinal))) next.Add(callback);
            if (!host.RedirectUris.SequenceEqual(next, StringComparer.Ordinal)) clients.SetRedirectUris(host.ClientId, next);
        }
        return wanted;
    }

    /// <summary>Removes the instance's client (its refresh tokens are revoked with it). Returns whether there was one.</summary>
    public static bool Remove(OidcClients clients, string instance) =>
        clients.AppClientOf(instance) is { } client && clients.Remove(client.ClientId);

    /// <summary>
    /// Gives every instance of the group's store a client, and each client the callbacks of the names bound to its instance; returns the names of the instances that got a client. An instance whose name the home cannot use
    /// (<see cref="OidcClients.RegisterApp"/> refuses a space, ':' or '/') is skipped.
    /// </summary>
    public static IReadOnlyList<string> Reconcile(StateDatabase state, AppInstanceStore instances, Func<string, IReadOnlyList<string>> namesOf, Uri appsPublicUrl, string? hostClientId = null)
    {
        var clients = new OidcClients(state);
        var made = new List<string>();
        var all = instances.List().Select(i => i.Name).ToList();
        foreach (var instance in all)
        {
            try
            {
                if (Ensure(clients, instance, CallbackOf(appsPublicUrl))) made.Add(instance);
                SyncRedirects(clients, instance, namesOf, appsPublicUrl, hostClientId, all);
            }
            catch (ArgumentException) { }
        }
        return made;
    }
}
