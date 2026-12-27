using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace DbDataKit.Apps;

/// <summary>
/// The host bindings as the apps host routes by them: <paramref name="source"/> answers the group's current bindings (a Gateway reads them from <c>gateway/host-bindings.yaml</c> of its configuration folder and keeps them for a few seconds),
/// so a binding added or removed is routed at the next request that reads them, with no restart.
/// </summary>
public sealed class AppBindings(Func<HostBindingList> source)
{
    /// <summary>The binding of <paramref name="host"/>, or null when nothing is bound there.</summary>
    public HostBinding? Find(string host) => source().Find(host);

    /// <summary>Whether an instance is bound to <paramref name="host"/>.</summary>
    public bool Serves(string host) => Find(host) is not null;

    /// <summary>The names bound to <paramref name="instance"/>.</summary>
    public IReadOnlyList<string> NamesOf(string instance) => source().NamesOf(instance);
}

/// <summary>
/// What the host worked out about a request: the binding of the name it came in at (null for a name nothing is bound to), the name, the path the browser used, the authority, and <see cref="Root"/>, the path the bound instance is
/// served at on that name (the proxy's prefix and the listener's base path, then <c>/</c>). Set by <see cref="AppAddressing.UseAppAddresses"/>, read by the endpoints.
/// </summary>
public sealed record AppAddressContext(HostBinding? Binding, string Host, string PublicPath, string Authority, string Root);

/// <summary>
/// Routing by <c>Host</c>. A request outside the apps module's path at a bound name is the bound instance's: it is rewritten to the instance's own address (<c>/apps/&lt;instance&gt;/...</c>) before the routes see it, so one set of routes serves
/// both, and the name's whole root is the app's. A path under the module's path (<c>/-/apps/...</c> on the Gateway) answers on every name nothing is bound to, so every instance's address is reachable there. At a bound name the session cookie
/// reaches every path, so under the module's path only the module's own paths (<c>/apps/-/...</c>) and the instances the bound instance's page draws answer (<see cref="ServesAt"/>); every other instance's address is a 404 there. An app that asked for
/// <c>origin: own</c> is served only at the names bound to it: at any other name its pages answer 404 naming them, since there it would run with that name's cookies.
/// Behind a reverse proxy the name is the one the listener in front took from a trusted proxy's <c>X-Forwarded-Host</c>, and the prefix is <c>X-Forwarded-Prefix</c>: the listener in front removes that header from every request that did not come
/// from a trusted proxy (<c>DbDataKit.Hosting.TrustedProxies</c>), so a request that still has it came through one.
/// Design: docs/apps.md#host-bindings
/// </summary>
public static class AppAddressing
{
    public const string ItemKey = "dbdatakit.app-address";

    /// <summary>The item a host that mounts the module under a prefix sets when it took the request's path from under that prefix: the path is then the module's own, never a bound app's.</summary>
    public const string ModulePathKey = "dbdatakit.apps-module-path";

    public static AppAddressContext? Of(HttpContext context) => context.Items.TryGetValue(ItemKey, out var v) ? v as AppAddressContext : null;

    /// <summary>The path the browser used (before the rewrite, with the proxy's prefix): what a redirect that keeps the person where they are must use.</summary>
    public static string PublicPath(HttpContext context) => Of(context)?.PublicPath ?? AppsPaths.ToPublic(context.Request.Path.Value ?? "/");

    /// <summary>
    /// Adds the routing to the pipeline. Call it before <c>UseRouting</c> (the rewritten path is what the routes match).
    /// <paramref name="basePath"/> is the base path of the listener the module is mounted on (<c>/data</c>, or empty): a bound name's app is served under it.
    /// </summary>
    public static IApplicationBuilder UseAppAddresses(this IApplicationBuilder app, AppBindings bindings, AppInstanceStore instances, string basePath = "")
    {
        return app.Use(async (context, next) =>
        {
            var request = context.Request;
            var authority = request.Host.Value ?? "";
            var prefix = "";
            if (First(request.Headers["X-Forwarded-Prefix"]) is { Length: > 0 } forwardedPrefix && forwardedPrefix.StartsWith('/') && !forwardedPrefix.Contains("..", StringComparison.Ordinal))
                prefix = forwardedPrefix.TrimEnd('/');
            var host = HostString.FromUriComponent(authority).Host.ToLowerInvariant();
            var path = request.Path.Value ?? "/";
            var publicPath = prefix + AppsPaths.ToPublic(path);
            var binding = bindings.Find(host);
            context.Items[ItemKey] = new AppAddressContext(binding, host, publicPath, authority, prefix + basePath + "/");

            if (IsModulePath(context, path))
            {
                // an app of its own origin is served only at its names: at another name it would run with that name's cookies
                if (OwnInstanceAt(instances, path) is { } own && binding?.Instance != own.Instance.Name)
                {
                    var names = bindings.NamesOf(own.Instance.Name);
                    await Text(context, 404, $"The app '{own.Instance.Name}' is served at a name of its own{(names.Count == 0 ? ", and none is bound to it" : "")}: " +
                        (names.Count == 0 ? $"bind one to the instance in {HostBindings.WhereEdited}." : string.Join(", ", names.Select(n => "https://" + n + "/"))));
                    return;
                }
                // at a bound name the session cookie's path is the name's root, so it reaches every path under /-/apps/ there: only the instances the bound one's page draws answer, or a page there could ask for another instance's token
                if (binding is not null && InstanceIn(path) is { } named && !ServesAt(instances, binding.Instance, named, BundleIn(path)))
                {
                    await Text(context, 404, "No such page at this address.");
                    return;
                }
                await next(context);
                return;
            }
            if (binding is null)
            {
                await next(context);
                return;
            }
            // the name's own pages: the listener's base path taken off, the instance's address put on
            if (basePath.Length > 0 && path != basePath && !path.StartsWith(basePath + "/", StringComparison.Ordinal)) { await Text(context, 404, "No such page at this address."); return; }
            var rest = path[basePath.Length..];
            if (!rest.StartsWith('/')) rest = "/" + rest;
            request.Path = new PathString("/apps/" + Uri.EscapeDataString(binding.Instance) + rest);
            await next(context);
        });
    }

    /// <summary>Whether the request is for the module's own paths: one its host took from under the module's prefix, or (with no prefix) one under <c>/apps/</c>.</summary>
    private static bool IsModulePath(HttpContext context, string path) =>
        context.Items.ContainsKey(ModulePathKey) || (AppsPaths.Prefix == AppsPaths.Default && (path == AppsPaths.Default || path.StartsWith(AppsPaths.BasePath, StringComparison.Ordinal)));

    /// <summary>
    /// Whether the instance <paramref name="instance"/> answers under the module's path at a name bound to <paramref name="bound"/>: the bound instance itself; when it is a portal, the instances it mounts (its mount pages, home
    /// dashboards and slots are frames of them, with their own bundles and tokens, and a slot's instance is always a mounted one); and when the bound instance is framed by a portal (its <c>portal</c> setting), that portal's slots and, for its logo and favicon,
    /// that portal's bundle. Every other instance answers 404 there.
    /// Design: docs/apps.md#host-bindings
    /// </summary>
    public static bool ServesAt(AppInstanceStore instances, string bound, string instance, bool bundle = false)
    {
        if (instance == bound) return true;
        if (instances.Resolve(bound) is not { } resolved) return false;
        if (Frames(resolved, instance)) return true;
        if (resolved.Instance.Settings.GetValueOrDefault(PortalChrome.PortalSetting) is { } named && instances.Resolve(named) is { Manifest.Kind: AppKind.Portal } framing)
            return framing.Manifest.Portal!.Slots.Values.Contains(instance) || (bundle && instance == framing.Instance.Name);
        return false;
    }

    /// <summary>Whether a page of the request's name may link to or frame <paramref name="instance"/>: always at a name nothing is bound to, and at a bound name only what <see cref="ServesAt"/> allows.</summary>
    public static bool ServesHere(HttpContext context, AppInstanceStore instances, string instance) =>
        Of(context) is not { Binding: { } binding } || ServesAt(instances, binding.Instance, instance);

    private static bool Frames(ResolvedInstance portal, string instance) =>
        portal.Manifest is { Kind: AppKind.Portal, Portal: { } spec } && spec.Mounts.Any(m => m.App == instance);

    /// <summary>The instance a path under <c>/apps/</c> names, or null for the module's own paths (<c>/apps/-/...</c>) and the module's root.</summary>
    private static string? InstanceIn(string path)
    {
        if (!path.StartsWith("/apps/", StringComparison.Ordinal)) return null;
        var name = Uri.UnescapeDataString(path[6..].Split('/', 2)[0]);
        return name.Length == 0 || name == "-" ? null : name;
    }

    /// <summary>Whether a path under <c>/apps/&lt;instance&gt;/</c> is one of the instance's bundle files.</summary>
    private static bool BundleIn(string path)
    {
        var parts = path.Split('/', 4);
        return parts.Length == 4 && (parts[3] + "/").StartsWith(AppSite.BundleFolder, StringComparison.Ordinal);
    }

    private static string? First(Microsoft.Extensions.Primitives.StringValues values) => values.Count == 0 ? null : values[0]?.Split(',')[0].Trim();

    private static ResolvedInstance? OwnInstanceAt(AppInstanceStore instances, string path)
    {
        if (InstanceIn(path) is not { } name) return null;
        // a preview of an own-origin app is served at its address under the module, in a sandboxed document: it checks a build, and the origin is the instance's it previews
        return instances.Resolve(name) is { Manifest.Origin: AppOrigin.Own, Instance.Previews: null } own ? own : null;
    }

    /// <summary>The redirect URI the home is asked to return to when a person signs in at a bound name: the name's own callback, as the browser addressed it; null at a name nothing is bound to (the client's configured one).</summary>
    public static string? CallbackFor(HttpContext context) =>
        Of(context) is { Binding: not null } at ? $"https://{at.Authority}{AppsPaths.Prefix}/-/callback" : null;

    /// <summary>The path of the session cookie: at a bound name the path its instance is served at there, elsewhere the module's path.</summary>
    public static string CookiePath(HttpContext context) => Of(context) is { Binding: not null } at ? at.Root : AppsPaths.BasePath;

    private static async Task Text(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "text/plain; charset=utf-8";
        context.Response.Headers["Cache-Control"] = "no-store";
        await context.Response.WriteAsync(message, Encoding.UTF8);
    }
}
